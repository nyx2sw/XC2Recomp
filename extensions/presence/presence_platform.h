/* SPDX-License-Identifier: GPL-3.0-or-later */
#ifndef XC2_PRESENCE_PLATFORM_H
#define XC2_PRESENCE_PLATFORM_H

#include <stdint.h>

#ifdef _WIN32
#include <windows.h>
#define PRESENCE_EXPORT __declspec(dllexport)
#define PLATFORM_PATH_SEPARATOR '\\'
typedef HANDLE DiscordSocket;
#define DISCORD_INVALID INVALID_HANDLE_VALUE

static int platform_read_guest(const void *source, void *out, size_t len) {
  SIZE_T got;
  return ReadProcessMemory(GetCurrentProcess(), source, out, len, &got) && got == len;
}
static uint64_t platform_ticks(void) { return GetTickCount64(); }
static void platform_sleep(unsigned ms) { Sleep(ms); }
static unsigned long platform_pid(void) { return GetCurrentProcessId(); }
static void platform_low_priority(void) { SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_LOWEST); }
static int platform_module_path(void *symbol, char *path, size_t cap) {
  HMODULE self;
  if (!GetModuleHandleExA(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
                          GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                          (LPCSTR)symbol, &self))
    return 0;
  DWORD n = GetModuleFileNameA(self, path, (DWORD)cap);
  return n && n < cap;
}
static DiscordSocket platform_connect(void) {
  for (int i = 0; i < 10; i++) {
    char name[32];
    snprintf(name, sizeof name, "\\\\.\\pipe\\discord-ipc-%d", i);
    HANDLE socket = CreateFileA(name, GENERIC_READ | GENERIC_WRITE, 0, NULL, OPEN_EXISTING, 0, NULL);
    if (socket != DISCORD_INVALID)
      return socket;
  }
  return DISCORD_INVALID;
}
static void platform_disconnect(DiscordSocket socket) { CloseHandle(socket); }
static int platform_write(DiscordSocket socket, const void *data, unsigned len) {
  DWORD n;
  return WriteFile(socket, data, len, &n, NULL) && n == len;
}
static int platform_read(DiscordSocket socket, void *data, unsigned len) {
  char *p = data;
  while (len) {
    DWORD n;
    if (!ReadFile(socket, p, len, &n, NULL) || !n)
      return 0;
    p += n;
    len -= n;
  }
  return 1;
}
static int platform_waiting(DiscordSocket socket) {
  DWORD waiting;
  return PeekNamedPipe(socket, NULL, 0, NULL, &waiting, NULL) ? (waiting != 0) : -1;
}
typedef void *(*PresenceWorker)(void *);
static PresenceWorker windows_worker;
static DWORD WINAPI platform_thread(void *unused) { windows_worker(unused); return 0; }
static int platform_start_worker(PresenceWorker worker) {
  windows_worker = worker;
  HANDLE thread = CreateThread(NULL, 256 * 1024, platform_thread, NULL, 0, NULL);
  if (!thread)
    return 0;
  CloseHandle(thread);
  return 1;
}

#else
#include <dlfcn.h>
#include <errno.h>
#include <pthread.h>
#include <sched.h>
#include <sys/resource.h>
#include <sys/socket.h>
#include <sys/time.h>
#include <sys/un.h>
#include <sys/uio.h>
#include <unistd.h>
#define PRESENCE_EXPORT __attribute__((visibility("default")))
#define PLATFORM_PATH_SEPARATOR '/'
typedef int DiscordSocket;
#define DISCORD_INVALID (-1)

static int platform_read_guest(const void *source, void *out, size_t len) {
  const struct iovec local = {.iov_base = out, .iov_len = len};
  const struct iovec remote = {.iov_base = (void *)source, .iov_len = len};
  return process_vm_readv(getpid(), &local, 1, &remote, 1, 0) == (ssize_t)len;
}
static uint64_t platform_ticks(void) {
  struct timespec now;
  clock_gettime(CLOCK_MONOTONIC, &now);
  return (uint64_t)now.tv_sec * 1000 + now.tv_nsec / 1000000;
}
static void platform_sleep(unsigned ms) {
  if (!ms) { sched_yield(); return; }
  struct timespec duration = {.tv_sec = ms / 1000, .tv_nsec = (long)(ms % 1000) * 1000000};
  while (nanosleep(&duration, &duration) && errno == EINTR) {}
}
static unsigned long platform_pid(void) { return (unsigned long)getpid(); }
static void platform_low_priority(void) { (void)setpriority(PRIO_PROCESS, 0, 19); }
static int platform_module_path(void *symbol, char *path, size_t cap) {
  Dl_info info;
  if (!dladdr(symbol, &info) || !info.dli_fname)
    return 0;
  int n = snprintf(path, cap, "%s", info.dli_fname);
  return n > 0 && (size_t)n < cap;
}
static DiscordSocket platform_connect(void) {
  const char *roots[] = {getenv("XDG_RUNTIME_DIR"), getenv("TMPDIR"), getenv("TMP"), getenv("TEMP"), "/tmp"};
  const char *subdirs[] = {"", "/app/com.discordapp.Discord", "/snap.discord"};
  for (unsigned r = 0; r < sizeof roots / sizeof roots[0]; r++) {
    if (!roots[r] || !*roots[r])
      continue;
    for (unsigned d = 0; d < sizeof subdirs / sizeof subdirs[0]; d++) {
      for (int i = 0; i < 10; i++) {
        struct sockaddr_un addr = {.sun_family = AF_UNIX};
        int n = snprintf(addr.sun_path, sizeof addr.sun_path, "%s%s/discord-ipc-%d", roots[r], subdirs[d], i);
        if (n < 0 || (size_t)n >= sizeof addr.sun_path)
          continue;
        DiscordSocket fd = socket(AF_UNIX, SOCK_STREAM | SOCK_CLOEXEC, 0);
        if (fd == DISCORD_INVALID)
          continue;
        const struct timeval timeout = {.tv_sec = 1};
        setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &timeout, sizeof timeout);
        setsockopt(fd, SOL_SOCKET, SO_SNDTIMEO, &timeout, sizeof timeout);
        if (connect(fd, (const struct sockaddr *)&addr, sizeof addr) == 0)
          return fd;
        close(fd);
      }
    }
  }
  return DISCORD_INVALID;
}
static void platform_disconnect(DiscordSocket fd) { close(fd); }
static int platform_write(DiscordSocket fd, const void *data, unsigned len) {
  const char *p = data;
  while (len) {
    ssize_t n = send(fd, p, len, MSG_NOSIGNAL);
    if (n < 0 && errno == EINTR) continue;
    if (n <= 0) return 0;
    p += n;
    len -= (unsigned)n;
  }
  return 1;
}
static int platform_read(DiscordSocket fd, void *data, unsigned len) {
  char *p = data;
  while (len) {
    ssize_t n = recv(fd, p, len, 0);
    if (n < 0 && errno == EINTR) continue;
    if (n <= 0) return 0;
    p += n;
    len -= (unsigned)n;
  }
  return 1;
}
static int platform_waiting(DiscordSocket fd) {
  char value;
  ssize_t n = recv(fd, &value, 1, MSG_DONTWAIT | MSG_PEEK);
  if (n > 0) return 1;
  if (n < 0 && (errno == EAGAIN || errno == EWOULDBLOCK || errno == EINTR)) return 0;
  return -1;
}
static int platform_start_worker(void *(*worker)(void *)) {
  pthread_t thread;
  if (pthread_create(&thread, NULL, worker, NULL))
    return 0;
  pthread_detach(thread);
  return 1;
}
#endif
#endif
