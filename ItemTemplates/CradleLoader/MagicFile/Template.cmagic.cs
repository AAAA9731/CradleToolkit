using System.Threading;
using System.Threading.Tasks;
using CradleLoader.Magic.Runtime;

namespace $rootnamespace$
{
    public sealed partial class $safeitemname$
    {
        /// <summary>
        /// Called once per cast. The magic runs while this Task is alive; however it exits
        /// (completion, cancellation, exception), the magic ends immediately and CradleLoader does the cleanup.
        /// </summary>
        private Task RunAsync(
            MagicRuntimeContext context,
            CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }
    }
}
