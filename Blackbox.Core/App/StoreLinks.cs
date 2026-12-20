namespace Blackbox.Core;

/// <summary>Sends store pages to the Steam or Epic app instead of the web browser. Other stores stay in the browser.</summary>
public static class StoreLinks
{
    /// <param name="has">Whether this PC has something that opens that kind of link.</param>
    public static string InApp(string address, Func<string, bool> has)
    {
        const string steam = "https://store.steampowered.com/app/", epic = "https://store.epicgames.com/";
        if (address.StartsWith(steam, StringComparison.OrdinalIgnoreCase))
        {
            var id = new string(address[steam.Length..].TakeWhile(char.IsAsciiDigit).ToArray());
            return id.Length > 0 && has("steam") ? "steam://store/" + id : address;
        }
        return address.StartsWith(epic, StringComparison.OrdinalIgnoreCase) && has("com.epicgames.launcher")
            ? "com.epicgames.launcher://store/" + address[epic.Length..] : address;
    }

    private static bool Registered(string scheme)
    {
        using var key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(scheme + @"\shell\open\command");
        return key != null;
    }

    public static void Open(string address)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(InApp(address, Registered)) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Log.Warn("Opening a store page: " + e.Message); }
    }
}
