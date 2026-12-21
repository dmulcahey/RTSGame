// Private local CrossingServer transport for the Apple silicon player.
// A session owns one pid until reaped, and each endpoint until its last I/O.
#include <crt_externs.h>
#include <errno.h>
#include <fcntl.h>
#include <limits.h>
#include <pthread.h>
#include <signal.h>
#include <spawn.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include <sys/socket.h>
#include <sys/wait.h>
#include <time.h>
#include <unistd.h>

typedef struct ServerChild {
    pid_t pid;
    int waiting;
    struct ServerChild *next;
} ServerChild;

// Never signal another subsystem's child, even when it has the same parent.
static pthread_mutex_t childLock = PTHREAD_MUTEX_INITIALIZER;
static ServerChild *children;

static int connectStream(posix_spawn_file_actions_t *actions, int endpoints[2], int target) {
    if (socketpair(AF_UNIX, SOCK_STREAM, 0, endpoints) < 0) return errno;
    for (int i = 0; i < 2; ++i) {
        int fd = endpoints[i];
        // Batch launches can start with standard descriptors closed. Keep
        // every source outside 0..2 so earlier dup2 actions never clobber it.
        if (fd <= STDERR_FILENO) {
            int copy = fcntl(fd, F_DUPFD_CLOEXEC, STDERR_FILENO + 1);
            if (copy < 0) return errno;
            endpoints[i] = copy;
            close(fd);
        } else if (fcntl(fd, F_SETFD, FD_CLOEXEC) < 0) return errno;
        int on = 1;
        if (setsockopt(endpoints[i], SOL_SOCKET, SO_NOSIGPIPE, &on, sizeof(on)) < 0)
            return errno;
    }
    return posix_spawn_file_actions_adddup2(actions, endpoints[1], target);
}

static char **serverEnvironment(int library) {
    static char setting[] = "CROSSING_MATCH_PIPE=1";
    char **current = *_NSGetEnviron();
    size_t n = 0;
    while (current[n]) ++n;
    char **env = calloc(n + 2, sizeof(*env));
    if (!env) return NULL;
    size_t used = 0;
    for (size_t i = 0; i < n; ++i)
        if (strncmp(current[i], setting, sizeof(setting) - 2) != 0)
            env[used++] = current[i];
    if (library) env[used] = setting;
    return env;
}

int CrossingServerSpawn(const char *absolutePath, const uint8_t *args, int length, int library,
                        int *pid, int *input, int *output, int *errors) {
    if (!pid || !input || !output || !errors) return -EINVAL;
    *pid = *input = *output = *errors = -1;
    if (pid == input || pid == output || pid == errors || input == output || input == errors ||
        output == errors || !absolutePath || absolutePath[0] != '/' ||
        strcmp(strrchr(absolutePath, '/'), "/CrossingServer") != 0 ||
        (library != 0 && library != 1) || !args || length <= 0) return -EINVAL;
    long limit = sysconf(_SC_ARG_MAX);
    if (limit > 0 && length > limit) return -E2BIG;
    if (args[length - 1] != 0 ||
        (strcmp((const char *)args, "--stdio") && strcmp((const char *)args, "--duel") &&
         strcmp((const char *)args, "--bot"))) return -EINVAL;

    size_t count = 0;
    for (int i = 0; i < length; ++i) if (!args[i]) ++count;
    char **argv = calloc(count + 2, sizeof(*argv));
    char **env = serverEnvironment(library);
    ServerChild *child = calloc(1, sizeof(*child));
    int rc = ENOMEM;
    int streams[3][2] = {{-1, -1}, {-1, -1}, {-1, -1}};
    if (!argv || !env || !child) goto cleanup;
    argv[0] = (char *)absolutePath;
    size_t index = 1;
    for (int i = 0; i < length; ++i)
        if (i == 0 || args[i - 1] == 0) argv[index++] = (char *)args + i;

    posix_spawnattr_t attr;
    posix_spawn_file_actions_t actions;
    rc = posix_spawnattr_init(&attr);
    if (rc) goto cleanup;
    rc = posix_spawn_file_actions_init(&actions);
    if (!rc) {
        rc = posix_spawnattr_setflags(&attr, POSIX_SPAWN_CLOEXEC_DEFAULT);
        for (int i = 0; !rc && i < (library ? 3 : 2); ++i)
            rc = connectStream(&actions, streams[i], i);
        if (!rc && !library)
            rc = posix_spawn_file_actions_addopen(&actions, STDERR_FILENO, "/dev/null", O_WRONLY, 0);
        if (!rc) rc = posix_spawn(&child->pid, absolutePath, &actions, &attr, argv, env);
        posix_spawn_file_actions_destroy(&actions);
    }
    posix_spawnattr_destroy(&attr);
    if (!rc) {
        *pid = child->pid;
        *input = streams[0][0];
        *output = streams[1][0];
        *errors = streams[2][0];
        pthread_mutex_lock(&childLock);
        child->next = children;
        children = child;
        pthread_mutex_unlock(&childLock);
    }
cleanup:
    for (int i = 0; i < 3; ++i) {
        if (streams[i][1] >= 0) close(streams[i][1]);
        if (rc && streams[i][0] >= 0) close(streams[i][0]);
    }
    if (rc) free(child);
    free(env);
    free(argv);
    return -rc;
}

// The managed stream checks the range against the pinned array length.
int CrossingServerRead(int fd, uint8_t *buffer, int offset, int count) {
    if (fd <= STDERR_FILENO) return -EBADF;
    if (offset < 0 || count < 0 || offset > INT_MAX - count || (count && !buffer)) return -EINVAL;
    if (!count) return 0;
    ssize_t n;
    do { n = recv(fd, buffer + offset, (size_t)count, 0); } while (n < 0 && errno == EINTR);
    return n < 0 ? -errno : (int)n;
}

int CrossingServerWrite(int fd, const uint8_t *buffer, int offset, int count) {
    if (fd <= STDERR_FILENO) return -EBADF;
    if (offset < 0 || count < 0 || offset > INT_MAX - count || (count && !buffer)) return -EINVAL;
    while (count > 0) {
        ssize_t n = send(fd, buffer + offset, (size_t)count, 0);
        if (n < 0 && errno == EINTR) continue;
        if (n <= 0) return n < 0 ? -errno : -EIO;
        offset += (int)n;
        count -= (int)n;
    }
    return 0;
}

int CrossingServerClose(int fd) {
    if (fd <= STDERR_FILENO) return -EBADF;
    return close(fd) < 0 ? -errno : 0;
}

static int waitForServer(pid_t pid, int timeoutMs, int force) {
    uint64_t deadline = clock_gettime_nsec_np(CLOCK_MONOTONIC) + (uint64_t)timeoutMs * 1000000;
    for (;;) {
        pid_t result = waitpid(pid, NULL, WNOHANG);
        if (result == pid) return 1;
        if (result < 0 && errno != EINTR) return -errno;
        // Only this owner may reap the child. An exit after the live check
        // keeps the pid reserved until the next waitpid.
        if (result == 0 && force) {
            if (kill(pid, SIGKILL) < 0 && errno != ESRCH) return -errno;
            force = 0;
            continue;
        }
        uint64_t now = clock_gettime_nsec_np(CLOCK_MONOTONIC);
        if (now >= deadline) return 0;
        // Bound the poll interval independently of the caller's deadline.
        uint64_t left = deadline - now;
        struct timespec pause = {0, left < 5000000 ? (long)left : 5000000};
        nanosleep(&pause, NULL);
    }
}

int CrossingServerWait(int pid, int timeoutMs, int force) {
    if (pid <= 1 || timeoutMs < 0 || (force != 0 && force != 1)) return -EINVAL;
    pthread_mutex_lock(&childLock);
    ServerChild *child = children;
    while (child && child->pid != pid) child = child->next;
    if (!child || child->waiting) {
        int error = child ? -EBUSY : -ECHILD;
        pthread_mutex_unlock(&childLock);
        return error;
    }
    child->waiting = 1;
    pthread_mutex_unlock(&childLock);
    int result = waitForServer(pid, timeoutMs, force);
    pthread_mutex_lock(&childLock);
    if (result == 1 || result == -ECHILD) {
        ServerChild **entry = &children;
        while (*entry != child) entry = &(*entry)->next;
        *entry = child->next;
        free(child);
        // With SIGCHLD ignored the kernel may already have reaped our
        // registered child. Unregistered pids still fail before waitpid.
        result = 1;
    } else child->waiting = 0;
    pthread_mutex_unlock(&childLock);
    return result;
}
