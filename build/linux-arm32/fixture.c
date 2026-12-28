/* Linked only into the simulator. Keep the real mmap, eventfd, poll and evdev read paths. */
#define _GNU_SOURCE
#define _FILE_OFFSET_BITS 64
#include <errno.h>
#include <fcntl.h>
#include <limits.h>
#include <linux/fb.h>
#include <linux/input.h>
#include <poll.h>
#include <stdarg.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/ioctl.h>
#include <sys/stat.h>
#include <unistd.h>

_Static_assert(sizeof(struct fb_fix_screeninfo) == 68, "armhf fb_fix_screeninfo");
_Static_assert(sizeof(struct fb_var_screeninfo) == 160, "fb_var_screeninfo");
_Static_assert(sizeof(struct input_event) == 16, "armhf input_event");

static int screen = -1, touch = -1, feed = -1, legacy;
static unsigned int remaining;
extern int __real_ioctl(int, unsigned long, ...);
extern int __real_poll(struct pollfd *, nfds_t, int);

static void set_bit(uint8_t *bits, int code) {
    bits[code / 8] |= 1u << (code % 8);
}

int __wrap_ioctl(int fd, unsigned long request, ...) {
    va_list args;
    va_start(args, request);
    void *arg = va_arg(args, void *);
    va_end(args);

    struct stat st;
    if (request == FBIOGET_FSCREENINFO && !fstat(fd, &st) && S_ISREG(st.st_mode)) {
        screen = fd;
        if (ftruncate(fd, 4096 * 1200)) _Exit(41);
        *(struct fb_fix_screeninfo *)arg = (struct fb_fix_screeninfo){
            .id = "SStar-test", .line_length = 4096, .smem_len = 4096 * 1200,
            .type = FB_TYPE_PACKED_PIXELS, .visual = FB_VISUAL_TRUECOLOR
        };
        return 0;
    }
    if (fd == screen && request == FBIOGET_VSCREENINFO) {
        *(struct fb_var_screeninfo *)arg = (struct fb_var_screeninfo){
            .xres = 1024, .yres = 600, .xres_virtual = 1024, .yres_virtual = 1200,
            .bits_per_pixel = 32, .red = {16,8,0}, .green = {8,8,0}, .blue = {0,8,0}
        };
        return 0;
    }
    if (request == EVIOCGBIT(EV_ABS, 64) && !fstat(fd, &st) && S_ISREG(st.st_mode)) {
        const char *cycles = getenv("AWAUI_TOUCH_CYCLES");
        char *end;
        if (!cycles) _Exit(43);
        unsigned long count = strtoul(cycles, &end, 10);
        if (*end || count < 1 || count > 1024) _Exit(43);
        remaining = (unsigned int)count;
        int pipes[2];
        if (pipe2(pipes, O_NONBLOCK | O_CLOEXEC) || dup3(pipes[0], fd, O_CLOEXEC) != fd) _Exit(42);
        close(pipes[0]);
        touch = fd;
        feed = pipes[1];
        legacy = getenv("LEGACY_TOUCH") != NULL;
        memset(arg, 0, 64);
        set_bit(arg, ABS_X);
        set_bit(arg, ABS_Y);
        if (!legacy) {
            set_bit(arg, ABS_MT_SLOT);
            set_bit(arg, ABS_MT_TRACKING_ID);
            set_bit(arg, ABS_MT_POSITION_X);
            set_bit(arg, ABS_MT_POSITION_Y);
        }
        return 64;
    }
    if (fd != touch) return __real_ioctl(fd, request, arg);
    if (request == EVIOCGBIT(EV_KEY, 64)) {
        memset(arg, 0, 64);
        set_bit(arg, BTN_TOUCH);
        return 64;
    }
    if (request == EVIOCGABS(ABS_MT_SLOT) || request == EVIOCGABS(ABS_X) ||
        request == EVIOCGABS(ABS_Y) || request == EVIOCGABS(ABS_MT_POSITION_X) ||
        request == EVIOCGABS(ABS_MT_POSITION_Y)) {
        int x = request == EVIOCGABS(ABS_X) || request == EVIOCGABS(ABS_MT_POSITION_X);
        *(struct input_absinfo *)arg = (struct input_absinfo){
            .maximum = request == EVIOCGABS(ABS_MT_SLOT) ? 4 : (x ? 1023 : 599)
        };
        return 0;
    }
    if (request == EVIOCGMTSLOTS(8)) {
        ((int32_t *)arg)[1] = 0;
        return 0;
    }
    errno = EINVAL;
    return -1;
}

#define EVENT(t,c,v) { .type = (t), .code = (c), .value = (v) }
#define ABS(c,v) EVENT(EV_ABS,c,v)
#define REPORT EVENT(EV_SYN,SYN_REPORT,0)
#define DROP EVENT(EV_SYN,SYN_DROPPED,0), REPORT
#define POSITION(x,y) ABS(ABS_MT_POSITION_X,x), ABS(ABS_MT_POSITION_Y,y)
#define DOWN(id,x,y) ABS(ABS_MT_TRACKING_ID,id), POSITION(x,y), EVENT(EV_KEY,BTN_TOUCH,1), REPORT
#define UP ABS(ABS_MT_TRACKING_ID,-1), EVENT(EV_KEY,BTN_TOUCH,0), REPORT
#define SINGLE(x,y) ABS(ABS_X,x), ABS(ABS_Y,y), EVENT(EV_KEY,BTN_TOUCH,1), REPORT
#define RELEASE EVENT(EV_KEY,BTN_TOUCH,0), REPORT

/* Pause, range, edge-to-edge drag, dropped report and a fresh tap after resync. */
static const struct input_event type_b[] = {
    ABS(ABS_MT_SLOT,0), DOWN(7,582,36), UP, DOWN(8,451,36), UP, DOWN(9,0,0),
    ABS(ABS_MT_SLOT,1), DOWN(10,100,200), ABS(ABS_MT_TRACKING_ID,-1), REPORT,
    ABS(ABS_MT_SLOT,0), POSITION(1023,599), REPORT, UP,
    DOWN(11,512,300), DROP, DOWN(12,582,36), UP
};
static const struct input_event single[] = {
    SINGLE(582,36), RELEASE, SINGLE(451,36), RELEASE, SINGLE(0,0),
    ABS(ABS_X,1023), ABS(ABS_Y,599), REPORT, RELEASE,
    SINGLE(512,300), DROP, SINGLE(582,36), RELEASE
};

_Static_assert(sizeof type_b <= PIPE_BUF && sizeof single <= PIPE_BUF, "atomic pipe writes");

int __wrap_poll(struct pollfd *fds, nfds_t count, int timeout) {
    if (remaining && count == 3 && touch >= 0 && fds[1].fd == touch) {
        if (fds[0].fd < 0) _Exit(43);
        /* A wakeup or EINTR can return to poll before the previous batch is drained. */
        int pending;
        if (__real_ioctl(touch, FIONREAD, &pending) < 0) return -1;
        if (!pending) {
            const void *events = legacy ? single : type_b;
            size_t length = legacy ? sizeof single : sizeof type_b;
            ssize_t written = write(feed, events, length);
            if (written < 0 && (errno == EINTR || errno == EAGAIN)) return -1;
            if (written != (ssize_t)length) _Exit(44);
            --remaining;
        }
    }
    return __real_poll(fds, count, timeout);
}
