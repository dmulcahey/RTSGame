// Private Watch-only side output. Unity owns the queue, command buffer and presentation.
#import <Foundation/Foundation.h>
#import <Metal/Metal.h>
#import <MetalFX/MetalFX.h>
#import "IUnityGraphics.h"
#import "IUnityGraphicsMetal.h"
#include <atomic>
#include <memory>

struct Request {
    void *color, *depth, *motion, *output;
    int seq, reset, reverse;
    float nearZ, farZ, fov, aspect, dt, jx, jy;
};
static_assert(sizeof(Request)==72);
static IUnityGraphicsMetalV2 *metal;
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
    if(!metal || !metal->MetalDevice) return -1;
    id<MTLDevice> d=metal->MetalDevice();
    Encoding frame;
    int handoff=frame.begin(metal);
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
extern "C" {
void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces *u) {
    auto *g=u->Get<IUnityGraphics>();
    if(g && g->GetRenderer()==kUnityGfxRendererMetal) {
        metal=u->Get<IUnityGraphicsMetalV2>();
        token=g->ReserveEventIDRange(1);
    }
}
void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginUnload() {
    accepted=0;
    previous=nil;
    if (@available(macOS 26.0, *)) effect=nil;
    metal=nullptr;
    for(int i=0;i<4;i++) scratch[i]=nil;
}
UnityRenderingEventAndData UNITY_INTERFACE_EXPORT CrossingMetalEvent(int *eventID, int size) {
    *eventID=token;
    if (@available(macOS 26.0, *)) return metal && size==int(sizeof(Request)) ? record : nullptr;
    return nullptr;
}
Request *UNITY_INTERFACE_EXPORT CrossingMetalCopy(const Request *r) {
    reply.store(0);
    return new Request(*r);
}
int UNITY_INTERFACE_EXPORT CrossingMetalReply() { return reply.load(); }
}
