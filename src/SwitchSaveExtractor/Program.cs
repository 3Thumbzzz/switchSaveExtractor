using SwitchSaveExtractor.UI;

namespace SwitchSaveExtractor;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        // Optional: --drive E:  --keys path  --out path  (used when relaunching elevated)
        string? Arg(string name)
        {
            int i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        Application.Run(new MainForm(Arg("--drive"), Arg("--keys"), Arg("--out")));
    }
}
