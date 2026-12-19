using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Blackbox.Core;

/// <summary>Windows' own English speech recognition, which the voice command needs. Shared with the installer.</summary>
public static class SpeechSetup
{
    private const string Capability = "Language.Speech~~~en-US~0.0.1.0";

    /// <summary>Windows lists a recognizer's languages as hex ids; English ones end in 09 (409, 809, ...).</summary>
    public static bool IsEnglish(string languages) =>
        languages.Split(';').Any(id => int.TryParse(id, System.Globalization.NumberStyles.HexNumber, null, out var n) && (n & 0x3FF) == 9);

    public static bool Installed
    {
        get
        {
            using var tokens = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Speech\Recognizers\Tokens");
            return tokens != null && tokens.GetSubKeyNames().Any(name =>
            {
                using var attributes = tokens.OpenSubKey(name + @"\Attributes");
                return attributes?.GetValue("Language") is string languages && IsEnglish(languages);
            });
        }
    }

    /// <summary>Asks Windows to add it. Windows shows its own permission prompt; nothing changes if it is refused.</summary>
    public static async Task<bool> Install()
    {
        try
        {
            var start = new ProcessStartInfo("powershell.exe",
                $"-NoProfile -Command \"$ErrorActionPreference='Stop'; Add-WindowsCapability -Online -Name '{Capability}'\"")
            { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
            using var process = Process.Start(start)!;
            await process.WaitForExitAsync();
            return process.ExitCode == 0 && Installed;
        }
        catch (Win32Exception) { return false; } // the permission prompt was declined
    }
}
