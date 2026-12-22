// Private Watch-only side output. Unity owns the queue, command buffer and presentation.
#import <Foundation/Foundation.h>
#import <Metal/Metal.h>
#import <MetalFX/MetalFX.h>
#import "IUnityGraphics.h"
#import "IUnityGraphicsMetal.h"
#include <atomic>
#include <memory>
#include <cmath>
#include <pthread.h>
#include <time.h>
#include <cstdint>
#include <os/signpost.h>

struct Request {
    void *color, *depth, *motion, *output;
    int seq, reset, reverse;
    float nearZ, farZ, fov, aspect, dt, jx, jy;
};
static_assert(sizeof(Request)==72);
static std::atomic<IUnityGraphicsMetalV2*> metal{nullptr};
static int token;
static std::atomic<int> reply{0};
static id<MTLFXFrameInterpolator> effect API_AVAILABLE(macos(26.0));
static id<MTLTexture> previous, scratch[4];
// Every request is downstream of a synchronous readback. A reset can never
// reuse caller-owned textures, previous colour or an interpolation context.
static int accepted;
static bool compatible(id<MTLTexture> t, MTLTextureUsage required) {
    return t && t.textureType==MTLTextureType2D && t.sampleCount==1 &&
           (t.usage==MTLTextureUsageUnknown || (t.usage&required)==required);
}
// IUnityGraphicsMetalV2 documents distinct paths for borrowing Unity's
// encoder and making our own. Choose the latter once, as in metal3. Never
// request a Unity encoder, or re-fetch its command buffer, inside this scope.
static std::atomic_flag inEvent=ATOMIC_FLAG_INIT;
class Encoding final {
    id<MTLCommandBuffer> cb=nil;
    bool held=false;
    bool busy=false;
public:
    Encoding()=default;
    Encoding(const Encoding&)=delete;
    Encoding& operator=(const Encoding&)=delete;
    ~Encoding() { if(held) inEvent.clear(); }
    int begin(IUnityGraphicsMetalV2 *api) {
        if(!api || !api->EndCurrentCommandEncoder || !api->CurrentCommandBuffer) return -11;
        if(held || inEvent.test_and_set()) return -15;
        held=true;
        api->EndCurrentCommandEncoder();
        cb=api->CurrentCommandBuffer();
        if(!cb) return -13;
        if(!ready()) {
            fprintf(stderr,"Watch MetalFX closed command buffer status %lu\n",(unsigned long)cb.status);
            return -14;
        }
        return 0;
    }
    bool ready() const {
        if(!held || !cb || busy) return false;
        const auto state=cb.status;
        return state==MTLCommandBufferStatusNotEnqueued || state==MTLCommandBufferStatusEnqueued;
    }
    id<MTLCommandBuffer> buffer() const { return ready()?cb:nil; }
    id<MTLDevice> device() const { return cb.device; }
    bool copyPixels(id<MTLTexture> from,id<MTLTexture> to) {
        if(!ready()) return false;
        busy=true;
        @try {
            id<MTLBlitCommandEncoder> blit=[cb blitCommandEncoder];
            if(!blit) return false;
            @try { [blit copyFromTexture:from toTexture:to]; }
            @finally { [blit endEncoding]; }
            return true;
        } @finally { busy=false; }
    }
    bool interpolate(id<MTLFXFrameInterpolator> fx) API_AVAILABLE(macos(26.0)) {
        if(!ready() || !fx) return false;
        busy=true;
        @try { [fx encodeToCommandBuffer:cb]; }
        @finally { busy=false; }
        return true;
    }
    bool onCompletion(int seq) {
        if(!ready()) return false;
        [cb addCompletedHandler:^(id<MTLCommandBuffer> buffer){
            reply.store(buffer.status==MTLCommandBufferStatusCompleted&&!buffer.error ? seq : -8);
        }];
        return true;
    }
};
static int encode(const Request &r) API_AVAILABLE(macos(26.0)) {
    auto *api=metal.load();
    if(!api || !api->MetalDevice) return -1;
    id<MTLDevice> d=api->MetalDevice();
    Encoding frame;
    int handoff=frame.begin(api);
    if(handoff) return handoff;
    if(!d || frame.device()!=d) return -2;
    if(![MTLFXFrameInterpolatorDescriptor supportsDevice:d]) return -3;
    id<MTLTexture> c=(__bridge id<MTLTexture>)r.color;
    id<MTLTexture> z=(__bridge id<MTLTexture>)r.depth;
    id<MTLTexture> m=(__bridge id<MTLTexture>)r.motion;
    id<MTLTexture> out=(__bridge id<MTLTexture>)r.output;
    auto describe=[&](const char *slot,id<MTLTexture> t) {
        fprintf(stderr,"CrossingMetal %d %s device=%d size=%lux%lu format=%lu storage=%lu usage=%lu type=%lu samples=%lu\n",
            r.seq,slot,int(t.device==d),(unsigned long)t.width,(unsigned long)t.height,(unsigned long)t.pixelFormat,
            (unsigned long)t.storageMode,(unsigned long)t.usage,(unsigned long)t.textureType,(unsigned long)t.sampleCount);
    };
    if (r.reset) { describe("color",c); describe("depth",z); describe("motion",m); describe("side",out); }
    if(c.device!=d || z.device!=d || m.device!=d || out.device!=d) return -41;
    if(c==out || z==out || m==out) return -42;
    if(c.width!=out.width || c.height!=out.height) return -43;
    if(z.width!=m.width || z.height!=m.height) return -44;
    if(c.pixelFormat!=MTLPixelFormatRGBA16Float) return -45;
    if(out.pixelFormat!=c.pixelFormat) return -46;
    if(m.pixelFormat!=MTLPixelFormatRG16Float) return -47;
    if(z.pixelFormat!=MTLPixelFormatDepth32Float && z.pixelFormat!=MTLPixelFormatDepth32Float_Stencil8 &&
       z.pixelFormat!=MTLPixelFormatR32Float && z.pixelFormat!=MTLPixelFormatDepth16Unorm) return -48;
    if(!r.reset && (!effect || r.seq!=accepted+1)) return -19;
    if(r.reset) {
        previous=nil;
        effect=nil;
        for(int i=0;i<4;i++) scratch[i]=nil;
        MTLFXFrameInterpolatorDescriptor *desc=[MTLFXFrameInterpolatorDescriptor new];
        desc.inputWidth=m.width; desc.inputHeight=m.height; desc.outputWidth=c.width; desc.outputHeight=c.height;
        desc.colorTextureFormat=c.pixelFormat; desc.depthTextureFormat=z.pixelFormat;
        desc.motionTextureFormat=m.pixelFormat; desc.outputTextureFormat=out.pixelFormat;
        // Unity exposes an opaque context only. Do not cast it to an Apple scaler.
        effect=[desc newFrameInterpolatorWithDevice:d];
        if(!effect) return -5;
        MTLTextureDescriptor *copy=[MTLTextureDescriptor texture2DDescriptorWithPixelFormat:c.pixelFormat
             width:c.width height:c.height mipmapped:NO];
        copy.storageMode=MTLStorageModePrivate;
        copy.usage=MTLTextureUsageShaderRead|effect.colorTextureUsage;
        previous=[d newTextureWithDescriptor:copy];
    }
    if(!previous||effect.inputWidth!=m.width||effect.inputHeight!=m.height||
       effect.outputWidth!=c.width||effect.outputHeight!=c.height||effect.depthTextureFormat!=z.pixelFormat)
        return -6;
    // MetalFX can require different usage flags than the scene surface. Keep those
    // resources private and copy exact pixels. Never relax an SDK usage contract.
    auto surface=[&](int slot,id<MTLTexture> src,MTLTextureUsage usage) -> id<MTLTexture> {
        if(src.textureType!=MTLTextureType2D || src.sampleCount!=1 ||
           src.storageMode==MTLStorageModeMemoryless) return nil;
        // The SDK destination must be private. A Unity shared destination is only
        // the receiver of the exact copy from our private result.
        if(compatible(src,usage) && (slot!=3 || src.storageMode==MTLStorageModePrivate)) return src;
        id<MTLTexture> tmp=scratch[slot];
        if(!tmp || tmp.width!=src.width || tmp.height!=src.height ||
           tmp.pixelFormat!=src.pixelFormat || !compatible(tmp,usage)) {
            MTLTextureDescriptor *desc=[MTLTextureDescriptor texture2DDescriptorWithPixelFormat:src.pixelFormat
                width:src.width height:src.height mipmapped:NO];
            desc.storageMode=MTLStorageModePrivate;
            desc.usage=MTLTextureUsageShaderRead|usage;
            tmp=scratch[slot]=[d newTextureWithDescriptor:desc];
            fprintf(stderr,"Watch MetalFX exact copy slot %d source usage %lu required %lu\n",
                    slot,(unsigned long)src.usage,(unsigned long)usage);
        }
        if(slot!=3 && tmp && !frame.copyPixels(src,tmp)) return nil;
        return tmp;
    };
    c=surface(0,c,effect.colorTextureUsage);
    z=surface(1,z,effect.depthTextureUsage);
    m=surface(2,m,effect.motionTextureUsage);
    id<MTLTexture> result=surface(3,out,effect.outputTextureUsage);
    if(!c||!m||!z||!result || result.storageMode!=MTLStorageModePrivate) return -7;
    if(r.reset && !frame.copyPixels(c,previous)) return -12;
    effect.colorTexture=c; effect.prevColorTexture=previous; effect.depthTexture=z; effect.motionTexture=m;
    effect.outputTexture=result; effect.depthReversed=r.reverse; effect.shouldResetHistory=r.reset;
    effect.nearPlane=r.nearZ; effect.farPlane=r.farZ; effect.fieldOfView=r.fov; effect.aspectRatio=r.aspect;
    effect.jitterOffsetX=r.jx; effect.jitterOffsetY=r.jy; effect.deltaTime=r.dt;
    effect.motionVectorScaleX=-float(m.width); effect.motionVectorScaleY=-float(m.height);
    bool encoded=frame.interpolate(effect);
    bool copied=encoded && (result==out || frame.copyPixels(result,out)) &&
                (r.reset || frame.copyPixels(c,previous));
    // Do not retain transient Unity textures as history.
    effect.colorTexture=nil; effect.prevColorTexture=nil; effect.depthTexture=nil;
    effect.motionTexture=nil; effect.outputTexture=nil;
    if(!encoded) return -16;
    if(!copied) return -12;
    if(!frame.onCompletion(r.seq)) return -17;
    accepted=r.seq;
    return 0;
}
static void UNITY_INTERFACE_API record(int code,void *pointer) {
    std::unique_ptr<Request> req(static_cast<Request*>(pointer));
    @autoreleasepool {
        @try {
            int error=-18;
            if (@available(macOS 26.0, *)) error=code==token&&req ? encode(*req) : -9;
            if(error) reply.store(error);
        } @catch(NSException *ex) {
            fprintf(stderr,"Watch MetalFX exception: %s\n",ex.reason.UTF8String);
            reply.store(-10);
        }
    }
}
// Camera tags only attach completion handlers. The diagnostic frame probes
// and isolated sensitivity control encode work as well. Unity owns commit.
namespace GpuClock {
static double hostSeconds() { return clock_gettime_nsec_np(CLOCK_UPTIME_RAW)*1.e-9; }
// Immutable serial is also the opaque plugin-event payload. A generation cannot
// be recycled while queued, executing or awaiting a completion. Single consumer.
struct Reply {
    uint64_t serial, buffer, registry, thread;
    double eventHost, gpuStart, gpuEnd, completeHost;
    int32_t result, status, error, unityQueue, mainThread, encoder;
    uint64_t cpuNs;
    uint32_t load, threads, gpuRounds, cpuRounds, first, last, cpuHash, reserved;
    // Frame probes have their own stream. A camera completion alone never
    // populates these fields or establishes a complete frame.
    uint64_t firstTick, lastTick, anchorGpu, anchorCpu, anchorLowNs, anchorHighNs, signpost;
    uint32_t witness;
    int32_t probe;
};
static_assert(sizeof(Reply)==192 && sizeof(void*)==8);
static constexpr uint64_t capacity=4096;
enum Phase:uint64_t { queued=1, attaching, submitted, ready };
struct Slot { std::atomic<uint64_t> state{0}; Reply row{}; };
static Slot slots[capacity];
static_assert(std::atomic<uint64_t>::is_always_lock_free);
static uint64_t salt;
static bool reserve(uint64_t serial) {
    if (!serial || serial>UINT64_MAX/8) return false;
    uint64_t expected=0;
    return slots[serial%capacity].state.compare_exchange_strong(expected,serial*8+queued);
}
static bool attach(uint64_t serial) {
    uint64_t expected=serial*8+queued;
    return slots[serial%capacity].state.compare_exchange_strong(expected,serial*8+attaching);
}
static void publish(const Reply& value) {
    auto& slot=slots[value.serial%capacity];
    slot.row=value;
    slot.state.store(value.serial*8+ready,std::memory_order_release);
}
static int take(uint64_t serial,Reply *value) {
    auto& slot=slots[serial%capacity];
    const auto state=slot.state.load(std::memory_order_acquire);
    if(!serial || (state>>3)!=serial) return -1;
    if((state&7)!=ready) return int(state&7);
    *value=slot.row;
    slot.state.store(0,std::memory_order_release);
    return ready;
}
// Every control dispatch writes all lanes into fresh storage. Two independent
// witnesses bind the completed output to this ticket and its iteration count.
// Keep this pipeline out of ordinary tagged and shipping execution.
enum Load : uint32_t { passive, reference, gpuLoad, cpuLoad };
static id<MTLComputePipelineState> pipeline;
static bool prepare(id<MTLDevice> device) {
    if(pipeline) return pipeline.device==device;
    NSString *source=@"#include <metal_stdlib>\n"
        "using namespace metal; "
        "kernel void pulse(device uint *out [[buffer(0)]], constant uint2 &p [[buffer(1)]], "
        "uint i [[thread_position_in_grid]]) { "
        "uint v=p.x+i; for(uint j=0;j<p.y;++j){v^=v<<13;v^=v>>17;v^=v<<5;} out[i]=v; }";
    NSError *error=nil;
    id<MTLLibrary> library=[device newLibraryWithSource:source options:nil error:&error];
    id<MTLFunction> function=[library newFunctionWithName:@"pulse"];
    if(function) pipeline=[device newComputePipelineStateWithFunction:function error:&error];
    if(!pipeline) fprintf(stderr,"Watch Metal control pipeline failed: %s\n",error.localizedDescription.UTF8String ?: "missing function");
    return pipeline!=nil;
}
static void cpuPulse(Reply& row) {
    // Unlike wall time, the thread CPU clock excludes time spent queued.
    row.cpuRounds=row.load==cpuLoad ? 1u<<20 : 8;
    volatile uint32_t state=1;
    const auto start=clock_gettime_nsec_np(CLOCK_THREAD_CPUTIME_ID);
    for(uint32_t i=0;i<row.cpuRounds;++i) {
        uint32_t v=state;
        v^=v<<13;v^=v>>17;v^=v<<5;
        state=v;
    }
    row.cpuNs=clock_gettime_nsec_np(CLOCK_THREAD_CPUTIME_ID)-start;
    row.cpuHash=state;
}
static id<MTLBuffer> pulse(id<MTLCommandBuffer> cb,Reply& row) {
    if(!prepare(cb.device)) return nil;
    cpuPulse(row);
    row.threads=1u<<18;
    row.gpuRounds=row.load==gpuLoad ? 4096 : 8;
    const uint32_t params[]={uint32_t(row.serial),row.gpuRounds};
    id<MTLBuffer> output=[cb.device newBufferWithLength:sizeof(uint32_t)*row.threads options:MTLResourceStorageModeShared];
    if(!output) return nil;
    id<MTLComputeCommandEncoder> encoder=[cb computeCommandEncoder];
    if(!encoder) return nil;
    @try {
        [encoder setComputePipelineState:pipeline];
        [encoder setBuffer:output offset:0 atIndex:0];
        [encoder setBytes:params length:sizeof(params) atIndex:1];
        [encoder dispatchThreads:MTLSizeMake(row.threads,1,1)
            threadsPerThreadgroup:MTLSizeMake(pipeline.threadExecutionWidth,1,1)];
    } @finally { [encoder endEncoding]; }
    return output;
}
// Bracket the complete offscreen Watch submission on Unity's queue, not
// individual buffers. Each edge owns its event, sample pair and witness up
// to completion. Signal/wait orders preceding and following queue work even
// when a driver overlaps command buffers. There is no CPU wait or commit.
enum Edge : uint32_t { openFrame=cpuLoad+1, closeFrame };
static os_log_t traceLog() {
    static os_log_t log=os_log_create("com.crossing.watch","Metal");
    return log;
}
static void correlate(id<MTLDevice> device,Reply& row) {
    MTLTimestamp cpu=0,gpu=0;
    row.anchorLowNs=clock_gettime_nsec_np(CLOCK_UPTIME_RAW);
    [device sampleTimestamps:&cpu gpuTimestamp:&gpu];
    row.anchorHighNs=clock_gettime_nsec_np(CLOCK_UPTIME_RAW);
    row.anchorGpu=gpu;
    row.anchorCpu=cpu;
}
static id<MTLCounterSet> clockSet(id<MTLDevice> device) {
    for(id<MTLCounterSet> item in device.counterSets)
        if([item.name isEqualToString:MTLCommonCounterSetTimestamp]) return item;
    return nil;
}
static int bracket(id<MTLCommandBuffer> cb,Reply& row,
                   id<MTLCounterSampleBuffer> __strong& stamps,id<MTLBuffer> __strong& witness) {
    id<MTLDevice> device=cb.device;
    if(![device supportsCounterSampling:MTLCounterSamplingPointAtStageBoundary]) return -1;
    id<MTLCounterSet> set=clockSet(device);
    if(!set) return -2;
    auto *descriptor=[MTLCounterSampleBufferDescriptor new];
    descriptor.counterSet=set;
    descriptor.storageMode=MTLStorageModeShared;
    descriptor.sampleCount=2;
    stamps=[device newCounterSampleBufferWithDescriptor:descriptor error:nullptr];
    if(!stamps) return -3;
    id<MTLEvent> event=[device newEvent];
    witness=[device newBufferWithLength:sizeof(uint32_t) options:MTLResourceStorageModeShared];
    if(!event || !witness) return -4;
    if(row.load==openFrame) correlate(device,row);
    auto *pass=[MTLBlitPassDescriptor blitPassDescriptor];
    pass.sampleBufferAttachments[0].sampleBuffer=stamps;
    pass.sampleBufferAttachments[0].startOfEncoderSampleIndex=0;
    pass.sampleBufferAttachments[0].endOfEncoderSampleIndex=1;
    [cb encodeSignalEvent:event value:1];
    [cb encodeWaitForEvent:event value:1];
    id<MTLBlitCommandEncoder> encoder=[cb blitCommandEncoderWithDescriptor:pass];
    if(!encoder) return -5;
    @try {
        encoder.label=row.load==openFrame?@"Watch frame begin":@"Watch frame end";
        [encoder fillBuffer:witness range:NSMakeRange(0,sizeof(uint32_t)) value:uint8_t(1+row.serial%255)];
    } @finally { [encoder endEncoding]; }
    [cb encodeSignalEvent:event value:2];
    [cb encodeWaitForEvent:event value:2];
    return 1;
}
static void resolveFrame(id<MTLCounterSampleBuffer> stamps,id<MTLBuffer> witness,Reply& row) {
    if(row.load==closeFrame) correlate(witness.device,row);
    NSData *data=[stamps resolveCounterRange:NSMakeRange(0,2)];
    if(data.length!=2*sizeof(MTLCounterResultTimestamp)) { row.probe=-6; return; }
    const auto *ticks=static_cast<const MTLCounterResultTimestamp*>(data.bytes);
    row.firstTick=ticks[0].timestamp;
    row.lastTick=ticks[1].timestamp;
    row.witness=*static_cast<const uint32_t*>(witness.contents);
    if(!row.firstTick || row.lastTick<row.firstTick || row.lastTick==MTLCounterErrorValue) row.probe=-7;
}
static void UNITY_INTERFACE_API tag(int code,void *payload) {
    const auto serial=reinterpret_cast<uintptr_t>(payload);
    if(!serial || !attach(serial)) return;
    Reply row{};
    row.serial=serial;
    row.eventHost=hostSeconds();
    row.status=-1;
    pthread_threadid_np(nullptr,&row.thread);
    row.mainThread=pthread_main_np();
    @autoreleasepool {
        @try {
            auto *api=metal.load();
            if(code<token+1 || code>token+1+int(closeFrame) || !api) {row.result=-1;publish(row);return;}
            row.load=uint32_t(code-token-1);
            Encoding scope;
            if(row.load && scope.begin(api)!=0) {row.result=-8;publish(row);return;}
            id<MTLCommandBuffer> cb=row.load?scope.buffer():api->CurrentCommandBuffer();
            if(!cb) {row.result=-2;publish(row);return;}
            if(cb.device!=api->MetalDevice()) {row.result=-3;publish(row);return;}
            row.registry=cb.device.registryID;
            row.unityQueue=(cb.commandQueue==api->CommandQueue());
            row.encoder=row.load ? -1 : (api->CurrentCommandEncoder()!=nil);
            // Process-local opaque token; match with the exact execution interval
            // because Metal may reuse the address after retirement.
            row.buffer=reinterpret_cast<uintptr_t>((__bridge void *)cb)^salt;
            row.status=int(cb.status);
            if(row.status>=int(MTLCommandBufferStatusCommitted)) {row.result=-4;publish(row);return;}
            id<MTLBuffer> output=nil;
            id<MTLCounterSampleBuffer> stamps=nil;
            if(row.load>=openFrame) {
                row.probe=bracket(cb,row,stamps,output);
                if(os_signpost_enabled(traceLog())) {
                    row.signpost=os_signpost_id_generate(traceLog());
                    os_signpost_interval_begin(traceLog(),row.signpost,"Watch edge to callback",
                        "ticket=%{public}llu edge=%{public}u",static_cast<unsigned long long>(row.serial),row.load);
                }
            } else if(row.load) {
                output=pulse(cb,row);
                if(!output) {row.result=-9;publish(row);return;}
            }
            slots[serial%capacity].state.store(serial*8+submitted);
            [cb addCompletedHandler:^(id<MTLCommandBuffer> finished) {
                Reply done=row;
                done.completeHost=hostSeconds();
                done.status=int(finished.status);
                done.error=int(finished.error.code);
                done.gpuStart=finished.GPUStartTime;
                done.gpuEnd=finished.GPUEndTime;
                if(finished.status!=MTLCommandBufferStatusCompleted || finished.error) done.result=-6;
                else if(!(done.gpuStart>0 && done.gpuEnd>done.gpuStart && std::isfinite(done.gpuEnd))) done.result=-7;
                else {
                    done.result=1;
                    if(row.probe==1) {
                        @try { resolveFrame(stamps,output,done); }
                        @catch(NSException *) { done.probe=-8; }
                    } else if(output && row.load<openFrame) {
                        const auto *words=static_cast<const uint32_t*>(output.contents);
                        done.first=words[0];
                        done.last=words[done.threads-1];
                    }
                }
                if(done.signpost)
                    os_signpost_interval_end(traceLog(),done.signpost,"Watch edge to callback",
                        "ticket=%{public}llu status=%{public}d",static_cast<unsigned long long>(done.serial),done.result);
                publish(done);
            }];
        } @catch(NSException *) {
            row.result=-5;
            publish(row);
        }
    }
}
}
extern "C" {
void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces *u) {
    auto *g=u->Get<IUnityGraphics>();
    if(g && g->GetRenderer()==kUnityGfxRendererMetal) {
        arc4random_buf(&GpuClock::salt,sizeof(GpuClock::salt));
        token=g->ReserveEventIDRange(2+int(GpuClock::closeFrame));
        metal.store(u->Get<IUnityGraphicsMetalV2>());
    }
}
void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginUnload() {
    accepted=0;
    previous=nil;
    if (@available(macOS 26.0, *)) effect=nil;
    GpuClock::pipeline=nil;
    metal.store(nullptr);
    for(int i=0;i<4;i++) scratch[i]=nil;
}
UnityRenderingEventAndData UNITY_INTERFACE_EXPORT CrossingMetalEvent(int *eventID, int size) {
    *eventID=token;
    if (@available(macOS 26.0, *)) return metal.load() && size==int(sizeof(Request)) ? record : nullptr;
    return nullptr;
}
Request *UNITY_INTERFACE_EXPORT CrossingMetalCopy(const Request *r) {
    reply.store(0);
    return new Request(*r);
}
int UNITY_INTERFACE_EXPORT CrossingMetalReply() { return reply.load(); }
UnityRenderingEventAndData UNITY_INTERFACE_EXPORT CrossingGpuEvent(int *eventID,int size,int *limit) {
    *eventID=token+1;
    *limit=int(GpuClock::capacity);
    return metal.load() && size==int(sizeof(GpuClock::Reply)) ? GpuClock::tag : nullptr;
}
int UNITY_INTERFACE_EXPORT CrossingGpuReserve(uint64_t serial,double *host) {
    *host=GpuClock::hostSeconds();
    return GpuClock::reserve(serial);
}
int UNITY_INTERFACE_EXPORT CrossingGpuRead(uint64_t serial,GpuClock::Reply *value) {
    return GpuClock::take(serial,value);
}
}
