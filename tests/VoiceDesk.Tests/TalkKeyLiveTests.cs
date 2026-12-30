using System.Collections.Concurrent;
using VoiceDesk.Core.Win;

namespace VoiceDesk.Tests;

/// <summary>
/// The real keyboard watch on the real Talk key, with no window at all: Caps Lock is pressed twice
/// through Windows, once short and once long, and the watch must tell a tap from a hold. It runs only
/// when the Desktop category is asked for.
/// </summary>
[Collection("Desktop")]
[Trait("Category", "Desktop")]
public class TalkKeyLiveTests
{
    [Fact]
    [Trait("Category", "Desktop")]
    public void A_real_Caps_Lock_press_reaches_the_watch_as_a_tap_and_as_a_hold()
    {
        var hands = new WinHands();
        using var watch = new InputWatch();
        var heard = new ConcurrentQueue<string>();
        watch.TalkPressed += () => heard.Enqueue("pressed");
        watch.TalkTap += () => heard.Enqueue("tap");
        watch.TalkDone += heldMs => heard.Enqueue("done");
        bool before = DesktopNative.CapsLockOn();
        watch.Start();
        try
        {
            // Without the mark the watch takes the press for the person's own, as it would a real finger.
            WinHands.Mark = UIntPtr.Zero;

            hands.KeyDown(DesktopNative.VK_CAPITAL);
            Thread.Sleep(80);
            hands.KeyUp(DesktopNative.VK_CAPITAL);
            Wait(() => heard.Count >= 2);

            hands.KeyDown(DesktopNative.VK_CAPITAL);
            Thread.Sleep(600);
            hands.KeyUp(DesktopNative.VK_CAPITAL);
            Wait(() => heard.Count >= 4);

            Assert.Equal(new[] { "pressed", "tap", "pressed", "done" }, heard.ToArray());
            Assert.Equal(before, DesktopNative.CapsLockOn());
        }
        finally
        {
            WinHands.Mark = WinHands.OwnMark;
            watch.Stop();
            if (DesktopNative.CapsLockOn() != before)
            {
                hands.KeyDown(DesktopNative.VK_CAPITAL);
                hands.KeyUp(DesktopNative.VK_CAPITAL);
            }
        }
    }

    private static void Wait(Func<bool> done)
    {
        for (int tries = 0; tries < 150 && !done(); tries++) Thread.Sleep(20);
    }
}
