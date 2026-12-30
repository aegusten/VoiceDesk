using VoiceDesk.Speech;

namespace VoiceDesk.Tests;

/// <summary>
/// The Talk key reports on a thread of its own, with no window and no message queue, and the
/// recording starts right there. The microphone object must be one that can live on such a thread.
/// </summary>
public class RecorderThreadTests
{
    [Fact]
    public void The_microphone_can_be_made_on_a_thread_without_a_message_queue()
    {
        Exception? problem = null;
        var plain = new Thread(() =>
        {
            try
            {
                // Only the object is made. No device is opened and nothing is recorded.
                Recorder.OpenDefault().Dispose();
            }
            catch (Exception e)
            {
                problem = e;
            }
        });
        plain.Start();
        Assert.True(plain.Join(10_000), "making the microphone object did not come back");

        Assert.Null(problem);
    }
}
