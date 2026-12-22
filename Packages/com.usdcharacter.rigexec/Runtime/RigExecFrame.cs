// The frame's executes off the main thread: players started in LateUpdate (RigExecPlayer with
// executeOffMainThread) run on TaskPool.Shared all at once, one worker per rig (each rig's own
// tasks spread over the rest of the pool when it is threaded), and Complete collects them at the
// start of PostLateUpdate, before anything renders. The main thread, while it waits, runs queued
// work itself. A player that collects late is left running through the frame's rendering and the
// next frame's scripts and physics, and collected by CompleteLate at the start of the next frame's
// PreLateUpdate, just before players gather again, so the main thread waits for it only if all of
// that took less time than the execute. Both are put into the player loop the first time a
// player starts; a host that drives frames itself (a batch loop, a test) calls them directly.
//
// The layout: while at most SpreadUpTo players execute in a frame, each rig's execute is spread over
// the pool; from more, each runs serially on one worker, so the rigs share the pool instead of
// competing for it. SpreadUpTo is a chosen default, not a measured optimum. The count is the larger of the last frame's
// and this frame's so far. Nothing allocates per frame.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;

namespace RigExec
{
    public static class RigExecFrame
    {
        static readonly List<RigExecPlayer> started = new List<RigExecPlayer>(16);
        static readonly List<RigExecPlayer> late = new List<RigExecPlayer>(16);
        static bool installed;
        static long firstStart;
        static int executesThisFrame, executesLastFrame;

        /// <summary>The most players executing in a frame for which each execute is spread over the pool.</summary>
        public const int SpreadUpTo = 2;

        /// <summary>Players whose execute is on the pool now (late ones included).</summary>
        public static int Pending => started.Count + late.Count;

        /// <summary>Whether an execute started now should be spread over the pool (see SpreadUpTo).</summary>
        public static bool SpreadNow => Math.Max(executesLastFrame, executesThisFrame + 1) <= SpreadUpTo;

        /// <summary>The last CompleteLate: the main thread's wait for late executes, and their collecting.</summary>
        public static double LateWaitMs { get; private set; }
        public static double LateCollectMs { get; private set; }

        /// <summary>The last Complete: milliseconds from the first start to the last execute finishing, the
        /// main thread's wait for them, and its collecting (upload and controls) after.</summary>
        public static double ReadyMs { get; private set; }
        public static double WaitMs { get; private set; }
        public static double CollectMs { get; private set; }
        public static int Collected { get; private set; }

        /// <summary>Executes Complete has collected since Play mode started (not those a player collected itself).</summary>
        public static long CollectedTotal { get; private set; }

        internal static void Start(RigExecPlayer player, IPoolJob job, bool collectLate = false)
        {
            if (!installed)
                Install();
            if (started.Count == 0)
                firstStart = Stopwatch.GetTimestamp();
            (collectLate ? late : started).Add(player);
            executesThisFrame++;
            TaskPool.Shared.Start(job);
        }

        static void WaitFor(RigExecPlayer player)
        {
            var pool = TaskPool.Shared;
            int idle = 0;
            while (player.Executing)
            {
                if (pool.RunAny())
                    idle = 0;
                else if (++idle < 64)
                    Thread.SpinWait(32);
                else
                    Thread.Yield();
            }
        }

        /// <summary>Wait for every started execute and collect each (upload, controls) on this, the main thread.
        /// A player whose execute failed throws here, after the others are collected.</summary>
        public static void Complete()
        {
            executesLastFrame = executesThisFrame;
            executesThisFrame = 0;
            if (started.Count == 0)
                return;
            long waiting = Stopwatch.GetTimestamp();
            long last = waiting;
            foreach (var player in started)
            {
                WaitFor(player);
                last = Math.Max(last, player.ExecuteFinished);
            }
            long collecting = Stopwatch.GetTimestamp();
            var failure = CollectAll(started);
            long done = Stopwatch.GetTimestamp();
            double ms = 1000.0 / Stopwatch.Frequency;
            ReadyMs = (Math.Max(last, firstStart) - firstStart) * ms;
            WaitMs = (collecting - waiting) * ms;
            CollectMs = (done - collecting) * ms;
            if (failure != null)
                throw failure;
        }

        /// <summary>Collect the executes left running through the last frame (players collecting late), waiting
        /// for any still running. Run at the start of PreLateUpdate, the next frame's.</summary>
        public static void CompleteLate()
        {
            if (late.Count == 0)
                return;
            long waiting = Stopwatch.GetTimestamp();
            foreach (var player in late)
                WaitFor(player);
            long collecting = Stopwatch.GetTimestamp();
            var failure = CollectAll(late);
            double ms = 1000.0 / Stopwatch.Frequency;
            LateWaitMs = (collecting - waiting) * ms;
            LateCollectMs = (Stopwatch.GetTimestamp() - collecting) * ms;
            if (failure != null)
                throw failure;
        }

        static Exception CollectAll(List<RigExecPlayer> players)
        {
            Exception failure = null;
            for (int i = 0; i < players.Count; i++)
            {
                try
                {
                    players[i].Collect();
                }
                catch (Exception error)
                {
                    failure ??= error;
                }
            }
            Collected = players.Count;
            CollectedTotal += players.Count;
            players.Clear();
            return failure;
        }

        // Wait for `player`'s execute if it is on the pool and take it off the list. Returns whether it was there
        // (so the caller collects it).
        internal static bool Forget(RigExecPlayer player)
        {
            var list = started;
            int index = started.IndexOf(player);
            if (index < 0)
            {
                list = late;
                index = late.IndexOf(player);
            }
            if (index < 0)
                return false;
            WaitFor(player);
            list.RemoveAt(index);
            return true;
        }

        // A fresh start each time Play mode starts, whether or not the domain was reloaded.
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Reset()
        {
            installed = false;
            started.Clear();
            late.Clear();
            CollectedTotal = 0;
            executesThisFrame = executesLastFrame = 0;
        }

        // The player loop's marker for CompleteLate.
        struct Late { }

        // Complete at the start of PostLateUpdate (after every LateUpdate, before the frame renders), and
        // CompleteLate at the start of PreLateUpdate (the next frame's, after its Update and physics, before
        // the Animator and LateUpdate).
        static void Install()
        {
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            if (loop.subSystemList == null)
                return;
            bool changed = Insert(ref loop, typeof(PostLateUpdate), typeof(RigExecFrame), Complete);
            changed |= Insert(ref loop, typeof(PreLateUpdate), typeof(Late), CompleteLate);
            if (changed)
                PlayerLoop.SetPlayerLoop(loop);
            installed = true;
        }

        static bool Insert(ref PlayerLoopSystem loop, Type phaseType, Type marker, PlayerLoopSystem.UpdateFunction update)
        {
            for (int i = 0; i < loop.subSystemList.Length; i++)
            {
                if (loop.subSystemList[i].type != phaseType)
                    continue;
                var phase = loop.subSystemList[i];
                var systems = phase.subSystemList ?? Array.Empty<PlayerLoopSystem>();
                foreach (var system in systems)
                    if (system.type == marker)
                        return false;
                var grown = new PlayerLoopSystem[systems.Length + 1];
                grown[0] = new PlayerLoopSystem { type = marker, updateDelegate = update };
                Array.Copy(systems, 0, grown, 1, systems.Length);
                phase.subSystemList = grown;
                loop.subSystemList[i] = phase;
                return true;
            }
            return false;
        }
    }
}
