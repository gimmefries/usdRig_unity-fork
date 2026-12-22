// The host side of rigexec_c's task dispatch (see "Threading" in rigexec_c.h): a small pool of
// worker threads that run the tasks an execute hands out, and a group per rig that counts its
// tasks so the rig's wait returns only once all of them, including tasks dispatched by tasks,
// have finished. The waiting thread runs queued tasks itself rather than sleeping, which the
// header allows because tasks never block on each other.
//
// Our own threads rather than Unity's job system: the runtime hands out tasks from inside a
// native call, at any depth and from any of its tasks, and a job must be scheduled from the main
// thread, so jobs would need a second queue anyway. Nothing here allocates after the queue has
// grown to an execute's widest fan-out.
//
// Besides the tasks an execute hands out, the pool takes whole jobs (RigExecFrame starts each
// player's execute as one), on a queue of their own. Idle workers take a job before a task, so
// every rig starts at once; a rig's wait runs tasks only, never another rig's whole job, so no
// execute's wait is held up behind someone else's.

using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace RigExec
{
    /// <summary>A whole job for the pool's workers (see TaskPool.Start).</summary>
    public interface IPoolJob
    {
        void Run();
    }

    public sealed class TaskPool : IDisposable
    {
        struct Job
        {
            public IntPtr Run;
            public IntPtr Task;
            public TaskGroup Group;
        }

        static TaskPool shared;
        static readonly object sharedGate = new object();

        readonly object gate = new object();
        readonly Thread[] threads;
        Job[] queue = new Job[256];
        IPoolJob[] jobs = new IPoolJob[16];
        int head, count, jobHead, jobCount, sleeping;
        bool stopping;

        /// <summary>One pool for every rig in the process: a thread per core but one, at least one.</summary>
        public static TaskPool Shared
        {
            get
            {
                lock (sharedGate)
                    return shared ??= new TaskPool(Math.Max(1, Environment.ProcessorCount - 1));
            }
        }

        public int ThreadCount => threads.Length;

        public TaskPool(int threadCount)
        {
            threads = new Thread[threadCount];
            for (int i = 0; i < threadCount; i++)
            {
                threads[i] = new Thread(Work) { IsBackground = true, Name = $"RigExec worker {i}" };
                threads[i].Start();
            }
        }

        internal void Enqueue(TaskGroup group, IntPtr run, IntPtr task)
        {
            lock (gate)
            {
                if (count == queue.Length)
                {
                    var grown = new Job[queue.Length * 2];
                    for (int i = 0; i < count; i++)
                        grown[i] = queue[(head + i) % queue.Length];
                    queue = grown;
                    head = 0;
                }
                queue[(head + count) % queue.Length] = new Job { Run = run, Task = task, Group = group };
                count++;
                if (sleeping > 0)
                    Monitor.Pulse(gate);
            }
        }

        /// <summary>Run `job` on a worker as soon as one is free. Run must not throw.</summary>
        public void Start(IPoolJob job)
        {
            lock (gate)
            {
                if (jobCount == jobs.Length)
                {
                    var grown = new IPoolJob[jobs.Length * 2];
                    for (int i = 0; i < jobCount; i++)
                        grown[i] = jobs[(jobHead + i) % jobs.Length];
                    jobs = grown;
                    jobHead = 0;
                }
                jobs[(jobHead + jobCount) % jobs.Length] = job;
                jobCount++;
                if (sleeping > 0)
                    Monitor.Pulse(gate);
            }
        }

        bool TryTakeJob(out IPoolJob job)
        {
            lock (gate)
            {
                if (jobCount == 0)
                {
                    job = null;
                    return false;
                }
                job = jobs[jobHead];
                jobs[jobHead] = null;
                jobHead = (jobHead + 1) % jobs.Length;
                jobCount--;
                return true;
            }
        }

        /// <summary>Run one queued whole job or task on this thread, if there is one (a waiting main thread helps).</summary>
        public bool RunAny()
        {
            if (TryTakeJob(out var whole))
            {
                whole.Run();
                return true;
            }
            return RunOne();
        }

        bool TryTake(out Job job)
        {
            lock (gate)
            {
                if (count == 0)
                {
                    job = default;
                    return false;
                }
                job = queue[head];
                queue[head] = default;
                head = (head + 1) % queue.Length;
                count--;
                return true;
            }
        }

        /// <summary>Run one queued task on this thread, if there is one.</summary>
        internal bool RunOne()
        {
            if (!TryTake(out var job))
                return false;
            Execute(job);
            return true;
        }

        static unsafe void Execute(in Job job)
        {
            ((delegate* unmanaged[Cdecl]<IntPtr, void>)job.Run)(job.Task);
            job.Group.Finished();
        }

        // An execute hands out tasks in quick bursts; a worker that has just run out of work waits
        // for more by spinning a little before it sleeps, so that it need not be woken for each
        // small task. The number of rounds is a chosen value.
        const int SpinRounds = 400;

        void Work()
        {
            while (true)
            {
                if (TryTakeJob(out var whole))
                {
                    whole.Run();
                    continue;
                }
                if (TryTake(out var job))
                {
                    Execute(job);
                    continue;
                }
                bool found = false;
                for (int round = 0; round < SpinRounds && !found; round++)
                {
                    Thread.SpinWait(30);
                    found = (Volatile.Read(ref jobCount) > 0 || Volatile.Read(ref count) > 0) &&
                            (TryTakeJob(out whole) || TryTake(out job));
                }
                if (found)
                {
                    if (whole != null)
                        whole.Run();
                    else
                        Execute(job);
                    continue;
                }
                lock (gate)
                {
                    sleeping++;
                    while (count == 0 && jobCount == 0 && !stopping)
                        Monitor.Wait(gate);
                    sleeping--;
                    if (stopping)
                        return;
                }
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                stopping = true;
                Monitor.PulseAll(gate);
            }
            foreach (var thread in threads)
                thread.Join();
        }
    }

    /// <summary>One rig's tasks on a pool: what the rig's dispatch and wait callbacks reach through
    /// their user pointer.</summary>
    public sealed class TaskGroup : IDisposable
    {
        static readonly DispatchFn dispatch = Dispatch;
        static readonly WaitFn wait = Wait;
        internal static readonly IntPtr DispatchPointer = Marshal.GetFunctionPointerForDelegate(dispatch);
        internal static readonly IntPtr WaitPointer = Marshal.GetFunctionPointerForDelegate(wait);

        readonly TaskPool pool;
        GCHandle self;
        int pending;

        public TaskGroup(TaskPool pool)
        {
            this.pool = pool;
            self = GCHandle.Alloc(this);
        }

        internal IntPtr User => GCHandle.ToIntPtr(self);

        internal void Finished() => Interlocked.Decrement(ref pending);

        [AOT.MonoPInvokeCallback(typeof(DispatchFn))]
        static void Dispatch(IntPtr user, IntPtr run, IntPtr task)
        {
            var group = (TaskGroup)GCHandle.FromIntPtr(user).Target;
            Interlocked.Increment(ref group.pending);
            group.pool.Enqueue(group, run, task);
        }

        [AOT.MonoPInvokeCallback(typeof(WaitFn))]
        static void Wait(IntPtr user)
        {
            var group = (TaskGroup)GCHandle.FromIntPtr(user).Target;
            int idle = 0;
            while (Volatile.Read(ref group.pending) > 0)
            {
                if (group.pool.RunOne())
                    idle = 0;
                else if (++idle < 64)
                    Thread.SpinWait(32);
                else
                    Thread.Yield();
            }
        }

        public void Dispose()
        {
            if (self.IsAllocated)
                self.Free();
        }
    }
}
