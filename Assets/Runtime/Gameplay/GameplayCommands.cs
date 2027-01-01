using System;
using System.Threading;
using System.Threading.Tasks;

namespace FFOne.Gameplay
{
    // Commands share the lifetime of one world entry. Projectile impacts and
    // emote repeats can overlap a player action on the main thread.
    internal sealed class GameplayCommands
    {
        readonly CancellationToken cancellation;
        readonly Action<string> error;
        int outstanding;

        internal bool Sending => outstanding > 0;

        internal GameplayCommands(CancellationToken cancellation, Action<string> error)
        {
            this.cancellation = cancellation;
            this.error = error;
        }

        internal async Task SendAsync(Func<Task> action)
        {
            outstanding++;
            try { await SendBackgroundAsync(action); }
            finally { outstanding--; }
        }

        internal async Task SendBackgroundAsync(Func<Task> action)
        {
            if (cancellation.IsCancellationRequested) return;
            try { await action(); }
            catch (OperationCanceledException) { }
            catch (Exception failure)
            {
                if (!cancellation.IsCancellationRequested) error?.Invoke(failure.Message);
            }
        }
    }
}
