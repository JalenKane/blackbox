using System.Net.Http;
using Blackbox.Core;

namespace Blackbox.App;

public partial class MainWindow
{
    private RemoteSession? _remote;
    private Sensors? _remoteSensors;

    /// <summary>A linked phone wants to connect to this PC.</summary>
    private async Task RemoteFromPhone()
    {
        try
        {
            var offer = await Account.RemoteOffer();
            if (offer.Length == 0) return;
            var access = RemoteAccess.Load();
            if (!access.Enabled || access.Pin.Length == 0)
            {
                await Account.RemoteAnswer("no:Turn on remote access on your PC first: Settings, then Phone.");
                return;
            }
            _remote?.Dispose();
            var sensors = _remoteSensors ??= new Sensors();
            var session = new RemoteSession(access, new RemoteHost(
                sensors.Read,
                () => _runningKeys.Count > 0 ? _performance.Frame?.Fps : null,
                () => _games.FirstOrDefault(g => _runningKeys.Contains(g.Key))?.Title ?? (_runningKeys.Count > 0 ? "a game" : null),
                () => _controllers.Engine.RemotePad()));
            session.Ended += () => { if (_remote == session) _remote = null; };
            _remote = session;
            try { await Account.RemoteAnswer(await session.Start(offer)); }
            catch (Exception e)
            {
                Log.Warn("Remote start: " + e.Message);
                session.Dispose();
                await Account.RemoteAnswer("no:Your PC could not open the connection.");
            }
        }
        catch (Exception e) when (e is AccountProblem or HttpRequestException or TaskCanceledException) { Log.Warn("Remote: " + e.Message); }
    }

    /// <summary>Ends any connection now: the switch was turned off, or the phones were unlinked.</summary>
    internal void EndRemote() => _remote?.Dispose();
}
