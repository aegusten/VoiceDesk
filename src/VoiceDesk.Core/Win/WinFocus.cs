using System.Windows.Automation;

namespace VoiceDesk.Core.Win;

/// <summary>Looks at the box that has the keyboard focus, in whatever program it is.</summary>
public static class WinFocus
{
    /// <summary>The longest the question may take. A program that gives no answer in time counts as "no password box".</summary>
    private const int MostMs = 400;

    /// <summary>True when the box with the keyboard focus hides what is typed into it, as a password box does.</summary>
    public static bool PasswordBoxHasFocus()
    {
        // The question goes to the other program and can hang when that program does. So it is asked on
        // another thread and given up after a short wait.
        Task<bool> ask = Task.Run(() =>
        {
            AutomationElement? box = AutomationElement.FocusedElement;
            return box != null && box.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty) is true;
        });

        try
        {
            return ask.Wait(MostMs) && ask.Result;
        }
        catch (AggregateException)
        {
            return false;
        }
    }
}
