using System.Runtime.ExceptionServices;
using System.Windows.Threading;

namespace VoiceDesk.Tests;

/// <summary>
/// WPF windows and controls can only be made on a thread of the single-apartment kind, and the
/// threads of the test runner are not. So a test that builds a window hands its body to this.
/// </summary>
internal static class Sta
{
    /// <summary>
    /// The one collection for every test class that makes WPF objects, on a thread of this kind, on
    /// a thread of its own or right where the test runs. xunit runs test classes side by side, and
    /// with several threads starting up WPF at the same moment the plain run now and then never
    /// ended. Classes of one collection run one after the other. The app has one such thread, so
    /// only the tests need this.
    /// </summary>
    public const string OneAtATime = "Windows made off screen";

    /// <summary>Runs the body on a new thread that may build WPF windows, and throws here what the body threw.</summary>
    public static void Run(Action body)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                body();
            }
            catch (Exception e)
            {
                failure = ExceptionDispatchInfo.Capture(e);
            }
            finally
            {
                // Ends the message queue WPF made for this thread, so nothing of the test lives on.
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(60)))
            throw new TimeoutException("The test did not end within 60 seconds.");
        failure?.Throw();
    }

    /// <summary>Runs, on the calling thread, the work that other threads handed to its windows.</summary>
    public static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
}
