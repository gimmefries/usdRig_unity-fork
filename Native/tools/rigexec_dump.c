/* rigexec_dump: play a .rigexec file through the C API and write what it computed.
 *
 *   rigexec_dump <file.rigexec> [--set <input>=<value>]... [--threads <n>] [--out <dir>]
 *                [--bench <input>|@none|@sets <steps>] [--stress <readers> <executes>]
 *
 * --set      author a scalar input before evaluating (repeatable)
 * --threads  run every execute through a pool of n threads of this tool's own
 *            (rxc_set_task_dispatch); 0, the default, runs serially
 * --out      write index.txt (one "<n>\t<count>\t<path>" line per point array), points_<n>.f32
 *            (xyz float32), joints.txt (paths) and joints.f64 (posed frames, 16 doubles each)
 * --bench    time the executes of <steps> steps: one input dragged; @none, nothing changed between
 *            executes; @sets, every --set input scaled a little at each step
 * --stress   <readers> threads at once, each with its own pair of rigs opened from the file, one
 *            dispatching to the pool (when --threads is given) and one serial; each runs <executes>
 *            executes with every --set input changing, and compares the pair's points after each
 *
 * Written in C on purpose: it proves the library is usable without any C++ on the caller's side.
 */
#include "rigexec_c.h"

#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

#if defined(_WIN32)
#  define WIN32_LEAN_AND_MEAN
#  include <windows.h>
typedef CRITICAL_SECTION pool_mutex;
typedef CONDITION_VARIABLE pool_cond;
typedef HANDLE pool_thread;
#  define MUTEX_INIT(m) InitializeCriticalSection(m)
#  define MUTEX_FREE(m) DeleteCriticalSection(m)
#  define LOCK(m) EnterCriticalSection(m)
#  define UNLOCK(m) LeaveCriticalSection(m)
#  define COND_INIT(c) InitializeConditionVariable(c)
#  define COND_FREE(c) ((void)0)
#  define COND_WAIT(c, m) SleepConditionVariableCS(c, m, INFINITE)
#  define COND_BROADCAST(c) WakeAllConditionVariable(c)
#else
#  include <pthread.h>
typedef pthread_mutex_t pool_mutex;
typedef pthread_cond_t pool_cond;
typedef pthread_t pool_thread;
#  define MUTEX_INIT(m) pthread_mutex_init(m, NULL)
#  define MUTEX_FREE(m) pthread_mutex_destroy(m)
#  define LOCK(m) pthread_mutex_lock(m)
#  define UNLOCK(m) pthread_mutex_unlock(m)
#  define COND_INIT(c) pthread_cond_init(c, NULL)
#  define COND_FREE(c) pthread_cond_destroy(c)
#  define COND_WAIT(c, m) pthread_cond_wait(c, m)
#  define COND_BROADCAST(c) pthread_cond_broadcast(c)
#endif

/* ------------------------------------------------------------------ a small thread pool
 * Jobs go on one queue. A group counts the jobs one rig's execute has dispatched and not yet
 * finished; waiting on a group runs queued jobs (any group's) until its count is zero, so a wait
 * never idles while there is work, and several rigs can share the pool at once. */

typedef struct pool_group pool_group;

typedef struct {
    rxc_task_fn run;
    void *task;
    pool_group *group;
} pool_job;

typedef struct {
    pool_mutex mutex;
    pool_cond cond;
    pool_job *jobs;
    size_t head, count, capacity;
    int stopping;
    pool_thread *threads;
    int thread_count;
} pool;

struct pool_group {
    pool *owner;
    long pending;
};

static int
pool_take(pool *p, pool_job *job)
{
    if (p->count == 0) {
        return 0;
    }
    *job = p->jobs[p->head];
    p->head = (p->head + 1) % p->capacity;
    --p->count;
    return 1;
}

static void
pool_finish(pool *p, pool_job *job)
{
    job->run(job->task);
    LOCK(&p->mutex);
    --job->group->pending;
    COND_BROADCAST(&p->cond);
    UNLOCK(&p->mutex);
}

#if defined(_WIN32)
static DWORD WINAPI
pool_worker(LPVOID arg)
#else
static void *
pool_worker(void *arg)
#endif
{
    pool *p = (pool *)arg;
    for (;;) {
        pool_job job;
        LOCK(&p->mutex);
        while (!p->stopping && !pool_take(p, &job)) {
            COND_WAIT(&p->cond, &p->mutex);
        }
        if (p->stopping) {
            UNLOCK(&p->mutex);
            return 0;
        }
        UNLOCK(&p->mutex);
        pool_finish(p, &job);
    }
}

static void
pool_dispatch(void *user, rxc_task_fn run, void *task)
{
    pool_group *group = (pool_group *)user;
    pool *p = group->owner;
    LOCK(&p->mutex);
    if (p->count == p->capacity) {
        size_t capacity = p->capacity ? 2 * p->capacity : 64;
        pool_job *jobs = (pool_job *)malloc(sizeof(pool_job) * capacity);
        for (size_t i = 0; i < p->count; ++i) {
            jobs[i] = p->jobs[(p->head + i) % p->capacity];
        }
        free(p->jobs);
        p->jobs = jobs;
        p->head = 0;
        p->capacity = capacity;
    }
    p->jobs[(p->head + p->count) % p->capacity] = (pool_job){run, task, group};
    ++p->count;
    ++group->pending;
    COND_BROADCAST(&p->cond);
    UNLOCK(&p->mutex);
}

static void
pool_wait(void *user)
{
    pool_group *group = (pool_group *)user;
    pool *p = group->owner;
    LOCK(&p->mutex);
    while (group->pending > 0) {
        pool_job job;
        if (pool_take(p, &job)) {
            UNLOCK(&p->mutex);
            pool_finish(p, &job);
            LOCK(&p->mutex);
        } else {
            COND_WAIT(&p->cond, &p->mutex);
        }
    }
    UNLOCK(&p->mutex);
}

static pool *
pool_start(int threads)
{
    pool *p = (pool *)calloc(1, sizeof(pool));
    MUTEX_INIT(&p->mutex);
    COND_INIT(&p->cond);
    p->thread_count = threads;
    p->threads = (pool_thread *)calloc((size_t)threads, sizeof(pool_thread));
    for (int i = 0; i < threads; ++i) {
#if defined(_WIN32)
        p->threads[i] = CreateThread(NULL, 0, pool_worker, p, 0, NULL);
#else
        pthread_create(&p->threads[i], NULL, pool_worker, p);
#endif
    }
    return p;
}

static void
pool_stop(pool *p)
{
    if (!p) {
        return;
    }
    LOCK(&p->mutex);
    p->stopping = 1;
    COND_BROADCAST(&p->cond);
    UNLOCK(&p->mutex);
    for (int i = 0; i < p->thread_count; ++i) {
#if defined(_WIN32)
        WaitForSingleObject(p->threads[i], INFINITE);
        CloseHandle(p->threads[i]);
#else
        pthread_join(p->threads[i], NULL);
#endif
    }
    free(p->threads);
    free(p->jobs);
    COND_FREE(&p->cond);
    MUTEX_FREE(&p->mutex);
    free(p);
}

/* ------------------------------------------------------------------ helpers */

static double
now_ms(void)
{
    struct timespec ts;
    timespec_get(&ts, TIME_UTC);
    return (double)ts.tv_sec * 1e3 + (double)ts.tv_nsec / 1e6;
}

static int
compare_double(const void *a, const void *b)
{
    const double x = *(const double *)a, y = *(const double *)b;
    return (x > y) - (x < y);
}

static FILE *
open_in(const char *dir, const char *name, const char *mode)
{
    char path[4096];
    snprintf(path, sizeof(path), "%s/%s", dir, name);
    FILE *file = fopen(path, mode);
    if (!file) {
        fprintf(stderr, "cannot write %s\n", path);
    }
    return file;
}

static int
write_outputs(const rxc_rig *rig, const char *dir)
{
    FILE *index = open_in(dir, "index.txt", "w");
    if (!index) {
        return 0;
    }
    const int32_t arrays = rxc_points_count(rig);
    for (int32_t i = 0; i < arrays; ++i) {
        char name[64];
        snprintf(name, sizeof(name), "points_%d.f32", (int)i);
        FILE *file = open_in(dir, name, "wb");
        if (!file) {
            fclose(index);
            return 0;
        }
        const int32_t count = rxc_points_size(rig, i);
        fwrite(rxc_points_data(rig, i), sizeof(float) * 3, (size_t)count, file);
        fclose(file);
        fprintf(index, "%d\t%d\t%s\n", (int)i, (int)count, rxc_points_path(rig, i));
    }
    fclose(index);

    const int32_t joints = rxc_joint_count(rig);
    FILE *names = open_in(dir, "joints.txt", "w");
    FILE *frames = open_in(dir, "joints.f64", "wb");
    if (!names || !frames) {
        return 0;
    }
    double *matrices = (double *)malloc(sizeof(double) * 16 * (size_t)(joints > 0 ? joints : 1));
    const int32_t written = rxc_joint_matrices(rig, 0, matrices, joints);
    for (int32_t i = 0; i < joints; ++i) {
        fprintf(names, "%s\n", rxc_joint_path(rig, i));
    }
    fwrite(matrices, sizeof(double) * 16, (size_t)written, frames);
    free(matrices);
    fclose(names);
    fclose(frames);
    return 1;
}

typedef struct {
    int32_t *index;
    double *value;
    int count;
} input_set;

/* Every --set input at step `step`: its value scaled by 0.5 + step / (2 * steps). */
static int
apply_scaled(rxc_rig *rig, const input_set *sets, int step, int steps)
{
    const double scale = 0.5 + 0.5 * (double)step / (double)(steps > 0 ? steps : 1);
    for (int i = 0; i < sets->count; ++i) {
        if (!rxc_set_input(rig, sets->index[i], sets->value[i] * scale)) {
            return 0;
        }
    }
    return 1;
}

static int
same_points(const rxc_rig *a, const rxc_rig *b)
{
    if (rxc_points_count(a) != rxc_points_count(b)) {
        return 0;
    }
    for (int32_t i = 0; i < rxc_points_count(a); ++i) {
        const int32_t count = rxc_points_size(a, i);
        if (count != rxc_points_size(b, i) ||
            memcmp(rxc_points_data(a, i), rxc_points_data(b, i), sizeof(float) * 3 * (size_t)count) != 0) {
            return 0;
        }
    }
    return 1;
}

typedef struct {
    const char *path;
    pool *shared;
    const input_set *sets;
    int executes;
    int mismatches;
    int failures;
} stress_job;

#if defined(_WIN32)
static DWORD WINAPI
stress_run(LPVOID arg)
#else
static void *
stress_run(void *arg)
#endif
{
    stress_job *job = (stress_job *)arg;
    char err[1024] = "";
    rxc_rig *threaded = rxc_open_file(job->path, err, sizeof(err));
    rxc_rig *serial = rxc_open_file(job->path, err, sizeof(err));
    pool_group group = {job->shared, 0};
    if (!threaded || !serial) {
        job->failures = job->executes;
        rxc_close(threaded);
        rxc_close(serial);
        return 0;
    }
    if (job->shared) {
        rxc_set_task_dispatch(threaded, pool_dispatch, pool_wait, &group);
    }
    for (int step = 0; step < job->executes; ++step) {
        /* A different pose every step, swinging back and forth through the --set values. */
        const int phase = step % 16;
        const int at = phase < 8 ? phase : 16 - phase;
        if (!apply_scaled(threaded, job->sets, at, 8) || !apply_scaled(serial, job->sets, at, 8) ||
            !rxc_execute(threaded) || !rxc_execute(serial)) {
            ++job->failures;
            continue;
        }
        if (!same_points(threaded, serial)) {
            ++job->mismatches;
        }
    }
    rxc_close(threaded);
    rxc_close(serial);
    return 0;
}

int
main(int argc, char **argv)
{
    if (argc < 2) {
        printf("usage: rigexec_dump <file.rigexec> [--set <input>=<value>]... [--threads <n>] [--out <dir>] "
               "[--bench <input>|@none|@sets <steps>] [--stress <readers> <executes>]\n");
        return 2;
    }
    printf("%s (API %d), usdRig %s, .rigexec format %d\n", rxc_version(), (int)rxc_api_version(),
           rxc_usdrig_commit(), (int)rxc_rigexec_format());

    char err[1024] = "";
    double start = now_ms();
    rxc_rig *rig = rxc_open_file(argv[1], err, sizeof(err));
    if (!rig) {
        printf("FATAL: %s\n", err);
        return 1;
    }
    printf("open + first execute: %.1f ms\n", now_ms() - start);
    printf("inputs: %d   point arrays: %d   joints: %d\n", (int)rxc_input_count(rig),
           (int)rxc_points_count(rig), (int)rxc_joint_count(rig));

    const char *out_dir = NULL;
    const char *bench_input = NULL;
    int bench_steps = 0, threads = 0, stress_readers = 0, stress_executes = 0;
    input_set sets = {(int32_t *)malloc(sizeof(int32_t) * (size_t)argc), (double *)malloc(sizeof(double) * (size_t)argc), 0};
    for (int i = 2; i < argc; ++i) {
        if (!strcmp(argv[i], "--set") && i + 1 < argc) {
            char *pair = argv[++i];
            char *equals = strrchr(pair, '=');
            if (!equals) {
                printf("FATAL: --set wants <input>=<value>, got %s\n", pair);
                return 2;
            }
            *equals = '\0';
            const int32_t index = rxc_find_input(rig, pair);
            if (index < 0) {
                printf("FATAL: no input named %s\n", pair);
                return 1;
            }
            if (!rxc_set_input(rig, index, atof(equals + 1))) {
                printf("FATAL: %s\n", rxc_last_error(rig));
                return 1;
            }
            sets.index[sets.count] = index;
            sets.value[sets.count] = atof(equals + 1);
            ++sets.count;
        } else if (!strcmp(argv[i], "--out") && i + 1 < argc) {
            out_dir = argv[++i];
        } else if (!strcmp(argv[i], "--threads") && i + 1 < argc) {
            threads = atoi(argv[++i]);
        } else if (!strcmp(argv[i], "--bench") && i + 2 < argc) {
            bench_input = argv[++i];
            bench_steps = atoi(argv[++i]);
        } else if (!strcmp(argv[i], "--stress") && i + 2 < argc) {
            stress_readers = atoi(argv[++i]);
            stress_executes = atoi(argv[++i]);
        } else {
            printf("unknown argument: %s\n", argv[i]);
            return 2;
        }
    }

    pool *shared = threads > 0 ? pool_start(threads) : NULL;
    pool_group group = {shared, 0};
    if (shared) {
        if (!rxc_set_task_dispatch(rig, pool_dispatch, pool_wait, &group)) {
            printf("FATAL: %s\n", rxc_last_error(rig));
            return 1;
        }
        printf("threads: %d\n", threads);
    }

    start = now_ms();
    if (!rxc_execute(rig)) {
        printf("FATAL: execute: %s\n", rxc_last_error(rig));
        return 1;
    }
    printf("execute after %d input set(s): %.2f ms\n", sets.count, now_ms() - start);
    for (int32_t i = 0; i < rxc_diagnostic_count(rig); ++i) {
        printf("diagnostic: %s\n", rxc_diagnostic(rig, i));
    }
    for (int32_t i = 0; i < rxc_points_count(rig); ++i) {
        printf("  %-44s %6d points  changed %d\n", rxc_points_path(rig, i), (int)rxc_points_size(rig, i),
               (int)rxc_points_changed(rig, i));
    }
    if (out_dir && !write_outputs(rig, out_dir)) {
        return 1;
    }

    if (bench_input && bench_steps > 0) {
        const int none = !strcmp(bench_input, "@none"), scaled = !strcmp(bench_input, "@sets");
        const int32_t index = none || scaled ? -1 : rxc_find_input(rig, bench_input);
        if (!none && !scaled && index < 0) {
            printf("FATAL: no input named %s\n", bench_input);
            return 1;
        }
        const double rest = index >= 0 ? rxc_input_default(rig, index) : 0.0;
        double *times = (double *)malloc(sizeof(double) * (size_t)bench_steps);
        for (int step = 0; step < bench_steps; ++step) {
            if (scaled) {
                apply_scaled(rig, &sets, step + 1, bench_steps);
            } else if (!none) {
                rxc_set_input(rig, index, rest + 0.25 * (double)(step + 1));
            }
            const double t = now_ms();
            if (!rxc_execute(rig)) {
                printf("FATAL: execute: %s\n", rxc_last_error(rig));
                return 1;
            }
            times[step] = now_ms() - t;
        }
        qsort(times, (size_t)bench_steps, sizeof(double), compare_double);
        printf("bench %s: median %.2f ms, p95 %.2f ms over %d steps\n", bench_input,
               times[bench_steps / 2], times[(bench_steps * 95) / 100 < bench_steps
                                                 ? (bench_steps * 95) / 100 : bench_steps - 1],
               bench_steps);
        free(times);
    }

    if (stress_readers > 0 && stress_executes > 0) {
        stress_job *jobs = (stress_job *)calloc((size_t)stress_readers, sizeof(stress_job));
        pool_thread *running = (pool_thread *)calloc((size_t)stress_readers, sizeof(pool_thread));
        start = now_ms();
        for (int i = 0; i < stress_readers; ++i) {
            jobs[i] = (stress_job){argv[1], shared, &sets, stress_executes, 0, 0};
#if defined(_WIN32)
            running[i] = CreateThread(NULL, 0, stress_run, &jobs[i], 0, NULL);
#else
            pthread_create(&running[i], NULL, stress_run, &jobs[i]);
#endif
        }
        int mismatches = 0, failures = 0;
        for (int i = 0; i < stress_readers; ++i) {
#if defined(_WIN32)
            WaitForSingleObject(running[i], INFINITE);
            CloseHandle(running[i]);
#else
            pthread_join(running[i], NULL);
#endif
            mismatches += jobs[i].mismatches;
            failures += jobs[i].failures;
        }
        printf("stress: %d readers x %d executes (%s) in %.1f s: %d mismatches, %d failures\n", stress_readers,
               stress_executes, shared ? "threaded against serial" : "serial against serial",
               (now_ms() - start) / 1e3, mismatches, failures);
        free(jobs);
        free(running);
    }

    rxc_close(rig);
    pool_stop(shared);
    free(sets.index);
    free(sets.value);
    return 0;
}
