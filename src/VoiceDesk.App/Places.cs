using System.IO;

namespace VoiceDesk.App;

/// <summary>Where the downloaded files live: the speech model, the model on this PC and its runner.</summary>
internal static class Places
{
    /// <summary>
    /// The nearest folder at or above the program that has a "models" folder in it. When VoiceDesk
    /// runs from the project that is the project folder. With none anywhere it is the fallback.
    /// </summary>
    public static string Home(string programFolder, Func<string, bool> folderExists, string fallback)
    {
        for (string? folder = programFolder.TrimEnd('\\', '/'); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
            if (folderExists(Path.Combine(folder, "models"))) return folder;
        return fallback;
    }

    public static string Home() => Home(
        AppContext.BaseDirectory,
        Directory.Exists,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoiceDesk"));

    /// <summary>A bare file name is a file in the models folder. A full path is kept as it is.</summary>
    public static string InModels(string home, string setting) =>
        Path.IsPathRooted(setting) ? setting : Path.Combine(home, "models", setting);

    /// <summary>Paths of the model on this PC that the settings leave empty become the usual places under the home.</summary>
    public static void Fill(VoiceDesk.Local.LocalSettings local, string home)
    {
        VoiceDesk.Local.LocalSettings usual = VoiceDesk.Local.LocalSettings.In(home);
        if (string.IsNullOrWhiteSpace(local.Runner)) local.Runner = usual.Runner;
        if (string.IsNullOrWhiteSpace(local.Model)) local.Model = usual.Model;
        if (string.IsNullOrWhiteSpace(local.Vision)) local.Vision = usual.Vision;
    }

    /// <summary>True when the typed words are nothing but the word that closes VoiceDesk.</summary>
    public static bool IsQuit(string? words) =>
        (words ?? "").Trim().ToLowerInvariant() is "quit" or "exit" or "выход";

    /// <summary>The folder for the step log. No picture and no words are ever written there.</summary>
    public static string Logs() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoiceDesk", "logs");
}
