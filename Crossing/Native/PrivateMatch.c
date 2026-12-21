// Only a descriptor returned by this open may be used with these functions.
// No window, input monitor, Cocoa run loop or Unity handle is involved.
#include <errno.h>
#include <fcntl.h>
#include <pthread.h>
#include <stdint.h>
#include <stdio.h>
#include <sys/stat.h>
#include <unistd.h>

// Unity may only load a native plug-in on its main thread. The player
// resolves the bundle before any worker can start a private recording.
int CrossingOnMainThread(void) {
    return pthread_main_np();
}

int CrossingPrivateOpen(const char *path) {
    return open(path, O_WRONLY | O_CLOEXEC | O_EXCL | O_CREAT | O_NOFOLLOW, S_IRUSR | S_IWUSR);
}

int CrossingPrivateWrite(int fd, const uint8_t *data, int offset, int count) {
    while (count > 0) {
        ssize_t n = write(fd, data + offset, (size_t)count);
        if (n < 0 && errno == EINTR) continue;
        if (n <= 0) return -1;
        offset += (int)n;
        count -= (int)n;
    }
    return 0;
}

int CrossingPrivateClose(int fd, int64_t expected) {
    struct stat info;
    int valid = fstat(fd, &info) == 0 && S_ISREG(info.st_mode) && info.st_size == expected &&
        !(info.st_mode & (S_IRWXG | S_IRWXO)) && fsync(fd) == 0;
    return close(fd) == 0 && valid ? 0 : -1;
}

int CrossingPrivatePublish(const char *pending, const char *path) {
    return renamex_np(pending, path, RENAME_EXCL);
}
