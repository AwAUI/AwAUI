/* Private to the ARMv7 framebuffer smoke test. 32-bit glibc 2.28, little endian.
 * Convert the time64 ABI used by the NativeAOT 11 runtime to the board ABI.
 * No system library replacement. Not suitable for timestamps beyond 2038. */
#define _GNU_SOURCE
#define _FILE_OFFSET_BITS 64
#include <errno.h>
#include <fcntl.h>
#include <pthread.h>
#include <stddef.h>
#include <stdint.h>
#include <string.h>
#include <sys/resource.h>
#include <sys/stat.h>
#include <time.h>

typedef struct { int64_t sec; int32_t nsec; int32_t pad; } TS;
typedef struct {
    uint64_t dev, ino;
    uint32_t mode, nlink, uid, gid;
    uint64_t rdev;
    int64_t length;
    int32_t blksize;
    int64_t blocks;
    TS access, modify, change;
} Stat;
typedef struct { int64_t us, uu, ss, su; long counts[14]; } Usage;

_Static_assert(sizeof(time_t)==4 && sizeof(off_t)==8 && sizeof(TS)==16, "armhf glibc");
_Static_assert(offsetof(Stat,access)==64 && sizeof(Stat)==112, "armhf stat with time64");
_Static_assert(sizeof(Usage)==88 && sizeof(struct rusage)-offsetof(struct rusage,ru_maxrss)==56, "rusage");

static TS wide(struct timespec t) { return (TS){t.tv_sec, t.tv_nsec, 0}; }
static int narrow(struct timespec *out, const TS *in) {
    if (in->sec > INT32_MAX || in->sec < INT32_MIN) return EOVERFLOW;
    *out=(struct timespec){(time_t)in->sec,in->nsec};
    return 0;
}

int __clock_gettime64(clockid_t clock, TS *out) {
    struct timespec t;
    int rc=clock_gettime(clock,&t);
    if (!rc) *out=wide(t);
    return rc;
}
int64_t __time64(int64_t *p) {
    int64_t t=time(NULL);
    if (p) *p=t;
    return t;
}
int __pthread_cond_timedwait64(pthread_cond_t *cond, pthread_mutex_t *mutex, const TS *until) {
    struct timespec t;
    /* Long runtime waits can use a deadline beyond the last time32 second. */
    TS deadline=*until;
    if (deadline.sec > INT32_MAX) deadline.sec=INT32_MAX;
    int err=narrow(&t,&deadline);
    return err ? err : pthread_cond_timedwait(cond,mutex,&t);
}
int __clock_nanosleep_time64(clockid_t clock,int flags,const TS *req,TS *rem) {
    struct timespec r, left={0};
    int err=narrow(&r,req);
    if (err) return err;
    int rc=clock_nanosleep(clock,flags,&r,rem?&left:NULL);
    if (rc==EINTR && rem && !(flags&TIMER_ABSTIME)) *rem=wide(left);
    return rc;
}
int __nanosleep64(const TS *req,TS *rem) {
    int err=__clock_nanosleep_time64(CLOCK_MONOTONIC,0,req,rem);
    if (err) { errno=err; return -1; }
    return 0;
}
static void convert_stat(const struct stat *a,Stat *b) {
    *b=(Stat){a->st_dev,a->st_ino,a->st_mode,a->st_nlink,a->st_uid,a->st_gid,a->st_rdev,
        a->st_size,a->st_blksize,a->st_blocks,wide(a->st_atim),wide(a->st_mtim),wide(a->st_ctim)};
}
#define STAT_ADAPTER(name,typ,fn) int name(typ v,Stat *out) { struct stat st; \
    int rc=fn(v,&st); if(!rc) convert_stat(&st,out); return rc; }
STAT_ADAPTER(__stat64_time64,const char *,stat)
STAT_ADAPTER(__fstat64_time64,int,fstat)
STAT_ADAPTER(__lstat64_time64,const char *,lstat)
int __futimens64(int fd,const TS *times) {
    struct timespec t[2];
    if(!times) return futimens(fd,NULL);
    for (int i=0; i<2; ++i) {
        if (times[i].nsec == UTIME_NOW || times[i].nsec == UTIME_OMIT)
            t[i]=(struct timespec){0,times[i].nsec};
        else if (narrow(&t[i],&times[i])) { errno=EOVERFLOW; return -1; }
    }
    return futimens(fd,t);
}
int __getrusage64(int who,Usage *out) {
    struct rusage r;
    int rc=getrusage(who,&r);
    if (rc) return rc;
    out->us=r.ru_utime.tv_sec; out->uu=r.ru_utime.tv_usec;
    out->ss=r.ru_stime.tv_sec; out->su=r.ru_stime.tv_usec;
    memcpy(out->counts,(const char*)&r+offsetof(struct rusage,ru_maxrss),sizeof(out->counts));
    return 0;
}
/* The demo uses no socket timestamps, timestamped ioctls or blocking lock deadlines.
 * Tail-call the corresponding glibc routine without touching variadic arguments. */
#define FORWARD(a,b) __asm__(".pushsection .text." #a ",\"ax\",%progbits\n" \
    ".arm\n.balign 4\n.global " #a "\n.type " #a ",%function\n" \
    #a ":\n b " #b "\n.size " #a ",.-" #a "\n.popsection\n")
FORWARD(__ioctl_time64,ioctl);
FORWARD(__fcntl_time64,fcntl64);
FORWARD(__prctl_time64,prctl);
FORWARD(__getsockopt64,getsockopt);
FORWARD(__setsockopt64,setsockopt);
FORWARD(__recvmsg64,recvmsg);
FORWARD(__sendmsg64,sendmsg);
