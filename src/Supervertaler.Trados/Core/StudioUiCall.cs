using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Supervertaler.Trados.Core
{
    /// <summary>
    /// Runs one Studio call on Studio's UI thread for an MCP tool, and watches
    /// while it runs: if Studio puts up a window that waits for a person
    /// (<see cref="StudioDialogs"/>) and it stays for <see cref="DialogPatience"/>,
    /// or the call outlasts its timeout, the tool gets that answer instead of
    /// waiting for ever (issue #140: an unattended pipeline has nobody to click).
    ///
    /// <para><b>What it cannot do.</b> A Studio call cannot be cancelled. When
    /// this returns <see cref="Outcome.Dialog"/> or <see cref="Outcome.TimedOut"/>,
    /// the call is still waiting inside Studio and finishes when the window is
    /// answered. <see cref="Result{T}.Pending"/> completes then; a caller holding
    /// state for the call (the document gate) releases it there, not on return.</para>
    ///
    /// <para>Call from a pool or bridge thread. On the UI thread itself it
    /// runs the call inline with no watch: waiting there would deadlock.</para>
    /// </summary>
    internal static class StudioUiCall
    {
        internal enum Outcome { Done, Failed, Dialog, TimedOut }

        internal sealed class Result<T>
        {
            public Outcome Outcome;
            public T Value;
            public Exception Error;
            public StudioDialogs.Dialog Dialog;
            /// <summary>The call itself; completes when Studio returns from it.</summary>
            public Task Pending;
            public bool Finished => Outcome == Outcome.Done || Outcome == Outcome.Failed;
        }

        /// <summary>How long a dialogue must stay before it counts: a window that
        /// flashes up and goes is Studio working, not asking.</summary>
        internal static readonly TimeSpan DialogPatience = TimeSpan.FromSeconds(2);

        private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(250);

        /// <param name="stopOnDialog">True: return as soon as a dialogue has stayed
        /// <see cref="DialogPatience"/>. False: report it through
        /// <paramref name="onDialog"/> (once per window, and null once it has gone)
        /// and keep waiting.</param>
        internal static Result<T> Run<T>(Func<T> f, TimeSpan timeout, bool stopOnDialog = true,
            Action<StudioDialogs.Dialog> onDialog = null, Action<TimeSpan> onTick = null)
        {
            var result = new Result<T>();
            if (!UiThread.InvokeRequired)
            {
                try { result.Value = f(); result.Outcome = Outcome.Done; }
                catch (Exception ex) { result.Error = Unwrap(ex); result.Outcome = Outcome.Failed; }
                result.Pending = Task.CompletedTask;
                return result;
            }

            var t = Task.Run(() => UiThread.Invoke(f));
            result.Pending = t;
            var sw = Stopwatch.StartNew();
            IntPtr seen = IntPtr.Zero, reported = IntPtr.Zero;
            var seenSince = TimeSpan.Zero;
            while (true)
            {
                // Not t.Wait: it throws when the call failed, and a failure is an
                // answer here, not an exception.
                if (((IAsyncResult)t).AsyncWaitHandle.WaitOne(Poll) || t.IsCompleted)
                {
                    if (t.IsFaulted) { result.Error = Unwrap(t.Exception); result.Outcome = Outcome.Failed; }
                    else { result.Value = t.Result; result.Outcome = Outcome.Done; }
                    return result;
                }
                onTick?.Invoke(sw.Elapsed);

                var d = StudioDialogs.Find();
                if (d == null)
                {
                    seen = IntPtr.Zero;
                    if (reported != IntPtr.Zero) { reported = IntPtr.Zero; result.Dialog = null; onDialog?.Invoke(null); }
                }
                else if (d.Handle != seen) { seen = d.Handle; seenSince = sw.Elapsed; }
                else if (sw.Elapsed - seenSince >= DialogPatience)
                {
                    result.Dialog = d;
                    if (stopOnDialog) { result.Outcome = Outcome.Dialog; return result; }
                    if (reported != d.Handle) { reported = d.Handle; onDialog?.Invoke(d); }
                }

                if (sw.Elapsed >= timeout)
                {
                    result.Outcome = result.Dialog != null && stopOnDialog ? Outcome.Dialog : Outcome.TimedOut;
                    return result;
                }
            }
        }

        private static Exception Unwrap(Exception ex)
        {
            while ((ex is AggregateException || ex is System.Reflection.TargetInvocationException) && ex.InnerException != null)
                ex = ex.InnerException;
            return ex;
        }

        /// <summary>
        /// The sentence a tool returns when Studio is waiting for a person:
        /// what Studio shows, that Supervertaler does not answer it, and what
        /// state that leaves. <paramref name="what"/> is the unfinished step,
        /// e.g. "closing \"spec.docx\"".
        /// </summary>
        internal static string DialogError(string what, StudioDialogs.Dialog d) =>
            DialogError(what, d?.Describe());

        /// <summary>The refusal when Studio already shows such a window before a
        /// tool starts: nothing is attempted, because the call would queue behind it.</summary>
        internal static string AlreadyWaiting(string described) =>
            $"Studio is showing a window that waits for an answer: {described ?? "(unknown window)"}. " +
            "Supervertaler does not answer Studio's windows; someone has to answer it in Studio (or close Studio) first.";

        internal static string DialogError(string what, string described) =>
            $"Studio is showing a window that waits for an answer: {described ?? "(unknown window)"}. " +
            $"Supervertaler does not answer Studio's windows, so {what} is waiting on it and has not finished. " +
            "Someone has to answer it in Studio (or close Studio); until then other document tools are refused.";
    }

    /// <summary>
    /// One document operation at a time (activate/close document, close
    /// project). Held from the start of a tool call until Studio has returned
    /// from its last call - which, when Studio is waiting on a dialogue, is
    /// after the tool has answered. Non-blocking: a second caller is refused,
    /// never queued, so nothing waits behind a dialogue.
    /// </summary>
    internal static class DocumentGate
    {
        private static int _held;
        private static string _holder;

        internal static bool TryEnter(string who)
        {
            if (Interlocked.CompareExchange(ref _held, 1, 0) != 0) return false;
            _holder = who;
            return true;
        }

        internal static void Exit()
        {
            _holder = null;
            Interlocked.Exchange(ref _held, 0);
        }

        internal static bool IsHeld => Volatile.Read(ref _held) != 0;
        internal static string Holder => _holder;

        /// <summary>Releases the gate when <paramref name="pending"/> completes
        /// (at once if it already has).</summary>
        internal static void ExitWhen(Task pending)
        {
            if (pending == null || pending.IsCompleted) { Exit(); return; }
            pending.ContinueWith(_ => Exit(), TaskScheduler.Default);
        }
    }
}
