// Only a descriptor returned by this open may be used for the file operations.
// No window, input monitor, Cocoa run loop or Unity handle is involved.
#define __STDC_WANT_LIB_EXT1__ 1
#include <CommonCrypto/CommonDigest.h>
#include <errno.h>
#include <fcntl.h>
#include <pthread.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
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

int CrossingPrivateSync(int fd, int64_t expected) {
    struct stat info;
    int valid = fstat(fd, &info) == 0 && S_ISREG(info.st_mode) && info.st_size == expected &&
        !(info.st_mode & (S_IRWXG | S_IRWXO));
    if (!valid) return -1;
    int result;
    do { result = fsync(fd); } while (result < 0 && errno == EINTR);
    return result;
}

int CrossingPrivateClose(int fd, int64_t expected) {
    int valid = CrossingPrivateSync(fd, expected) == 0;
    return close(fd) == 0 && valid ? 0 : -1;
}

int CrossingPrivatePublish(const char *pending, const char *path) {
    return renamex_np(pending, path, RENAME_EXCL);
}

// A digest is private to one synchronous match operation. Only the SDK
// defines the context layout. No page or result pointer survives a call.
void CrossingDigestClose(CC_SHA256_CTX *context) {
    if (!context) return;
    memset_s(context, sizeof *context, 0, sizeof *context);
    free(context);
}

CC_SHA256_CTX *CrossingDigestCreate(void) {
    CC_SHA256_CTX *context = calloc(1, sizeof *context);
    if (context && CC_SHA256_Init(context) != 1) {
        CrossingDigestClose(context);
        return NULL;
    }
    return context;
}

int CrossingDigestUpdate(CC_SHA256_CTX *context, const uint8_t *data, int length, int offset, int count) {
    if (!context || offset < 0 || offset > length || count < 0 || count > length - offset) return 0;
    if (!count) return 1;
    return data && CC_SHA256_Update(context, data + offset, (CC_LONG)count) == 1;
}

int CrossingDigestFinal(CC_SHA256_CTX *context, uint8_t *digest, int length) {
    return context && digest && length == CC_SHA256_DIGEST_LENGTH && CC_SHA256_Final(digest, context) == 1;
}
