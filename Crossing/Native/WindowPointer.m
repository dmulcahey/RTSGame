// Only observe events already delivered to the player's own window. Never
// sample the system-wide cursor to resolve a click or a drag.
#import <AppKit/AppKit.h>
#import <Metal/Metal.h>
#import <os/lock.h>

static id monitor;
static os_unfair_lock stateLock = OS_UNFAIR_LOCK_INIT;
typedef struct {
    double x, y, width, height;
    unsigned int serial;
} Position;
static Position positions[4];
static bool diagnose;
static bool trial;

static void install(void) {
    if (monitor) return;
    diagnose = [NSProcessInfo.processInfo.arguments containsObject:@"-crossing-click-check"];
    trial = [NSProcessInfo.processInfo.arguments containsObject:@"-crossing-scale"];
    if (!diagnose && !trial) return;
    NSEventMask mask = NSEventMaskLeftMouseDown | NSEventMaskLeftMouseDragged |
        NSEventMaskLeftMouseUp | NSEventMaskRightMouseDown | NSEventMaskMouseMoved |
        NSEventMaskScrollWheel | NSEventMaskOtherMouseDragged;
    monitor = [NSEvent addLocalMonitorForEventsMatchingMask:mask handler:^NSEvent *(NSEvent *event) {
        NSWindow *window = event.window ?: NSApp.keyWindow ?: NSApp.mainWindow;
        if (!window) return event;
        NSView *view = window.contentView;
        NSRect bounds = view.bounds;
        if (bounds.size.width < 1 || bounds.size.height < 1) return event;
        NSPoint location = event.locationInWindow;
        if (!event.window) location = [window convertPointFromScreen:location];
        NSPoint p = [view convertPoint:location fromView:nil];
        int role = event.type == NSEventTypeLeftMouseDown ? 1 :
            event.type == NSEventTypeRightMouseDown ? 2 :
            event.type == NSEventTypeLeftMouseUp ? 3 : 0;
        double vertical = (p.y - bounds.origin.y) / bounds.size.height;
        double x = (p.x - bounds.origin.x) / bounds.size.width;
        double y = view.isFlipped ? 1 - vertical : vertical;
        if (diagnose && (role || event.type == NSEventTypeLeftMouseDragged)) {
            fprintf(stderr, "LOCAL EVENT %d normalized %.6f %.6f bounds %.0f %.0f scale %.1f fullscreen %d origin %.0f %.0f\n",
                    role, x, y, bounds.size.width, bounds.size.height, window.backingScaleFactor,
                    (window.styleMask & NSWindowStyleMaskFullScreen) != 0, bounds.origin.x, bounds.origin.y);
        }
        os_unfair_lock_lock(&stateLock);
        Position sample = {x, y, bounds.size.width, bounds.size.height, positions[0].serial + 1};
        positions[0] = sample;
        if (role) positions[role] = sample;
        os_unfair_lock_unlock(&stateLock);
        return event;
    }];
}

void CrossingPointerStart(void) {
    if ([NSThread isMainThread]) install();
    else dispatch_async(dispatch_get_main_queue(), ^{ install(); });
}

// The scale fixture posts a right click only to its own NSApplication queue.
// This exercises AppKit, Unity's input update and the normal overlay hit test
// without moving the user's cursor or generating any system-wide events.
void CrossingTrialClick(double x, double y) {
    dispatch_async(dispatch_get_main_queue(), ^{
        if (!trial || !monitor) return;
        NSWindow *window = NSApp.mainWindow ?: NSApp.keyWindow;
        if (!window) {
            for (NSWindow *candidate in NSApp.windows)
                if (candidate.isVisible && [candidate.title isEqualToString:@"The Crossing"]) {
                    window = candidate;
                    break;
                }
        }
        NSView *view = window.contentView;
        if (!view || x < 0 || x > 1 || y < 0 || y > 1) {
            fprintf(stderr, "INVALID TRIAL TARGET %.4f %.4f game window %d\n", x, y, view != nil);
            return;
        }
        NSRect bounds = view.bounds;
        NSPoint point = NSMakePoint(bounds.origin.x + x * bounds.size.width,
            bounds.origin.y + (view.isFlipped ? 1 - y : y) * bounds.size.height);
        NSPoint location = [view convertPoint:point toView:nil];
        for (int down = 1; down >= 0; --down) {
            NSEvent *event = [NSEvent mouseEventWithType:down ? NSEventTypeRightMouseDown : NSEventTypeRightMouseUp
                location:location modifierFlags:0 timestamp:NSProcessInfo.processInfo.systemUptime
                windowNumber:window.windowNumber context:nil eventNumber:0 clickCount:1 pressure:down];
            if (event) [NSApp postEvent:event atStart:NO];
        }
    });
}

unsigned int CrossingPointerRead(int role, double *x, double *y, double *w, double *h) {
    if (role < 0 || role > 3) return 0;
    os_unfair_lock_lock(&stateLock);
    Position sample = positions[role];
    os_unfair_lock_unlock(&stateLock);
    *x = sample.x;
    *y = sample.y;
    *w = sample.width;
    *h = sample.height;
    return sample.serial;
}

void CrossingPointerStop(void) {
    dispatch_async(dispatch_get_main_queue(), ^{
        if (monitor) [NSEvent removeMonitor:monitor];
        monitor = nil;
    });
}

// The opt-in field controller shares the Mac bundle, never the pointer fixture.
// Sample advice on the game thread. No object destruction or Unity callback
// occurs on the memory-pressure queue.
@interface CrossingPressure : NSObject
@property(nonatomic, strong) id<MTLDevice> device;
@property(nonatomic, strong) dispatch_source_t source;
@property(atomic) unsigned long pressure;
@end
@implementation CrossingPressure
@end

void *CrossingPressureStart(void) {
    CrossingPressure *state = [CrossingPressure new];
    id<MTLDevice> device = MTLCreateSystemDefaultDevice();
    if (device.hasUnifiedMemory) state.device = device;
    state.source = dispatch_source_create(DISPATCH_SOURCE_TYPE_MEMORYPRESSURE, 0,
        DISPATCH_MEMORYPRESSURE_NORMAL | DISPATCH_MEMORYPRESSURE_WARN | DISPATCH_MEMORYPRESSURE_CRITICAL,
        dispatch_get_global_queue(QOS_CLASS_UTILITY, 0));
    if (state.source) {
        __weak CrossingPressure *weakState = state;
        dispatch_source_set_event_handler(state.source, ^{
            CrossingPressure *owner = weakState;
            if (owner) owner.pressure = dispatch_source_get_data(owner.source);
        });
        dispatch_activate(state.source);
    }
    return (__bridge_retained void *)state;
}

void CrossingPressureRead(void *handle, uint64_t *allocated, uint64_t *advice, int *thermal, int *warning,
                          int *lowPower) {
    CrossingPressure *state = (__bridge CrossingPressure *)handle;
    *allocated = state.device.currentAllocatedSize;
    *advice = state.device.recommendedMaxWorkingSetSize;
    *thermal = (int)NSProcessInfo.processInfo.thermalState;
    *lowPower = NSProcessInfo.processInfo.lowPowerModeEnabled;
    *warning = state.source ? (state.pressure & (DISPATCH_MEMORYPRESSURE_WARN | DISPATCH_MEMORYPRESSURE_CRITICAL)) != 0 : -1;
}

void CrossingPressureStop(void *handle) {
    CrossingPressure *state = (__bridge_transfer CrossingPressure *)handle;
    if (state.source) dispatch_source_cancel(state.source);
}

// URP exposes the player swap chain, not the physical EDR potential of the
// screen containing its window. AppKit alone reads the latter, on its thread.
// Use a ticket so an answer from before a move or wake can never be reused.
typedef struct {
    uint64_t ticket;
    uint32_t display;
    double potential, headroom, minHz, maxHz;
} WindowDisplay;

static WindowDisplay readDisplay(uint64_t ticket) {
    WindowDisplay result = { .ticket = ticket };
    // Keep the original game window even if the optional inspector on a
    // second screen becomes key. A destroyed window clears the weak ref.
    static __weak NSWindow *player;
    NSWindow *window = player ?: NSApp.mainWindow;
    if (!window.isVisible || window.isMiniaturized || !window.contentView) return result;
    NSScreen *screen = window.screen;
    if (!screen) return result;
    player = window;
    if (@available(macOS 26.0, *)) result.display = screen.CGDirectDisplayID;
    else result.display = [screen.deviceDescription[@"NSScreenNumber"] unsignedIntValue];
    result.potential = screen.maximumPotentialExtendedDynamicRangeColorComponentValue;
    result.headroom = screen.maximumExtendedDynamicRangeColorComponentValue;
    if (screen.maximumRefreshInterval > 0) result.minHz = 1 / screen.maximumRefreshInterval;
    if (screen.minimumRefreshInterval > 0) result.maxHz = 1 / screen.minimumRefreshInterval;
    return result;
}

int CrossingWindowDisplay(uint64_t ticket, uint32_t *display, double *potential, double *headroom,
                          double *minHz, double *maxHz) {
    WindowDisplay result;
    if (NSThread.isMainThread) result = readDisplay(ticket);
    else {
        // Never block a Unity worker waiting for a main thread that may be
        // waiting on it. At most one read is queued across all frames.
        static os_unfair_lock lock = OS_UNFAIR_LOCK_INIT;
        static bool pending;
        static WindowDisplay completed;
        os_unfair_lock_lock(&lock);
        result = completed;
        if (!pending && result.ticket != ticket) {
            pending = true;
            dispatch_async(dispatch_get_main_queue(), ^{
                WindowDisplay sample = readDisplay(ticket);
                os_unfair_lock_lock(&lock);
                completed = sample;
                pending = false;
                os_unfair_lock_unlock(&lock);
            });
        }
        os_unfair_lock_unlock(&lock);
        if (result.ticket != ticket) return 0;
    }
    *display = result.display;
    *potential = result.potential;
    *headroom = result.headroom;
    *minHz = result.minHz;
    *maxHz = result.maxHz;
    return 1;
}
