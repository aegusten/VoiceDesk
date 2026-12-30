using System.IO;
using System.Text.Json;

namespace VoiceDesk.App;

/// <summary>
/// What VoiceDesk itself remembers between two starts. Kept apart from the settings on purpose: the
/// person edits those by hand, and a dragged pill must never write old settings over new ones.
/// </summary>
internal sealed record Remembered(bool Live = false, double? Left = null, double? Top = null)
{
    public static string FilePath => Path.Combine(Path.GetDirectoryName(Settings.FilePath)!, "state.json");

    public static Remembered Load(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<Remembered>(File.ReadAllText(path)) ?? new Remembered();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new Remembered();
        }
    }

    public void Save(string path)
    {
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this));
        File.Move(temp, path, overwrite: true);
    }
}
