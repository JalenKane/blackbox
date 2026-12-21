using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Blackbox.App.Studio;
using Blackbox.Core;

namespace Blackbox.App;

/// <summary>Calls with friends. The talking happens on the Call page inside STXCORE, or in Edge if that page cannot be shown.</summary>
public sealed class Calls : IDisposable
{
    // only while a friend is on; this is what keeps the free service within its daily limit
    private readonly DispatcherTimer _ring = new() { Interval = TimeSpan.FromSeconds(10) };
    private readonly FriendsService _friends;
    private long _rung, _rungRoom;
    private bool _busy;

    private readonly AppSettings _settings;

    public Calls(FriendsService friends, AppSettings settings)
    {
        (_friends, _settings) = (friends, settings);
        _ring.Tick += async (_, _) => await Check();
        void Watch()
        {
            var needed = !friends.LiveNow && friends.List.Friends.Any(f => f.Online);
            if (needed == _ring.IsEnabled) return;
            if (needed) { _ring.Start(); _ = Check(); }
            else _ring.Stop();
        }
        friends.Changed += Watch;
        friends.Pushed += what =>
        {
            if (what is "ring" or "live") _ = Check();
            if (what == "live") Watch();
        };
    }

    /// <summary>The call page inside the app.</summary>
    public CallView? View { get; set; }

    public async Task Call(string friend)
    {
        try { Open(await Account.StartCall(friend)); }
        catch (Exception e)
        {
            Log.Warn("Call: " + e.Message);
            Dialog.Info(e is AccountProblem ? e.Message : "Could not start the call. Check your internet.", "No call");
        }
    }

    public async Task CallGroup(long id)
    {
        try { Open(await Account.JoinGroupCall(id), group: true); }
        catch (Exception e)
        {
            Log.Warn("Group call: " + e.Message);
            Dialog.Info(e is AccountProblem ? e.Message : "Could not join the call. Check your internet.", "No call");
        }
    }

    private async Task Check()
    {
        if (_busy || _friends.Quiet) return;
        _busy = true;
        try
        {
            if (await Account.Ringing() is { } call && (call.Room is { } room ? room.Id != _rungRoom : call.Id != _rung))
            {
                if (call.Room != null) _rungRoom = call.Room.Id;
                else _rung = call.Id;
                Ring(call);
            }
        }
        catch (Exception e) { Log.Warn("Calls: " + e.Message); }
        _busy = false;
    }

    private void Ring(IncomingCall call)
    {
        var window = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
            ShowActivated = false, Topmost = true, Width = 340, SizeToContent = SizeToContent.Height,
        };
        var room = call.Room;
        window.Content = Card(_friends, room?.From ?? call.From, async answer =>
        {
            window.Close(); // stops the ringtone
            try
            {
                if (room != null)
                {
                    // declining a group call only quiets it here; the others carry on
                    if (answer) await CallGroup(room.Group);
                    return;
                }
                if (answer) Open(await Account.AnswerCall(call.Id));
                else { UiSounds.Play("hangup"); await Account.DeclineCall(call.Id); }
            }
            catch (Exception e)
            {
                Log.Warn("Call: " + e.Message);
                if (answer) Toast.Show("Call", e is AccountProblem ? e.Message : "Could not answer.");
            }
        }, room == null ? "is calling you" : "is calling " + room.Name);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(40) };
        timer.Tick += (_, _) => window.Close(); // missed
        var tone = new System.Media.SoundPlayer(new System.IO.MemoryStream(Chime.Ringtone()));
        // the caller may give up first: then the ringing stops too
        var watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        watch.Tick += async (_, _) =>
        {
            try
            {
                var still = await Account.Ringing();
                if ((room == null ? still?.Id != call.Id : still?.Room?.Id != room.Id) && watch.IsEnabled) window.Close();
            }
            catch (Exception e) { Log.Warn("Calls: " + e.Message); }
        };
        window.Closed += (_, _) =>
        {
            timer.Stop();
            watch.Stop();
            tone.Stop();
            tone.Dispose();
        };
        window.Loaded += (_, _) =>
        {
            window.Left = SystemParameters.WorkArea.Right - window.ActualWidth - 16;
            window.Top = SystemParameters.WorkArea.Bottom - window.ActualHeight - 100;
            try { tone.PlayLooping(); }
            catch (Exception e) when (e is InvalidOperationException or System.IO.IOException) { Log.Warn("Ringtone: " + e.Message); }
            watch.Start();
            timer.Start();
        };
        window.Show();
    }

    public static FrameworkElement Card(FriendsService friends, string from, Action<bool> answer, string says = "is calling you")
    {
        var face = Avatar.Circle(from, friends.Picture(from), 56, Ui.Good);
        face.Margin = new Thickness(0, 0, 12, 0);
        var words = Ui.Stack(Ui.Label(from, 15, bold: true), Ui.Label(says, 12, Ui.Dim));
        words.VerticalAlignment = VerticalAlignment.Center;
        var top = new DockPanel();
        DockPanel.SetDock(face, Dock.Left);
        top.Children.Add(face);
        top.Children.Add(words);
        var buttons = Ui.Row(Ui.Button("Answer", () => answer(true), true), Ui.Button("Decline", () => answer(false)));
        buttons.Margin = new Thickness(68, 8, 0, 0);
        return new Border
        {
            Background = Ui.Panel, BorderBrush = Ui.Good, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 12, 12, 8), Child = Ui.Stack(top, buttons),
        };
    }

    private async void Open(string ticket, bool group = false)
    {
        // after the # nothing is sent to the server with the request for the page
        var s = _settings;
        var address = Account.Server + (group ? "/room#" : "/call#") + ticket + "&mic=" + Uri.EscapeDataString(s.CallMic) + "&out=" + Uri.EscapeDataString(s.CallSpeaker)
            + $"&iso={s.CallIsolation}&sens={s.CallSensitivity}&vol={s.CallVolume}";
        if (View != null)
        {
            View.ShareSound = s.CallShareSound;
            View.Overlay = s.CallOverlay;
            if (await View.Open(address)) return;
        }
        try { Process.Start(new ProcessStartInfo("msedge.exe", $"--app={address} --window-size=420,740") { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception)
        {
            try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose(); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Dialog.Info("A web browser is needed for calls, and none would open.", "No call");
            }
        }
    }

    public void Dispose()
    {
        _ring.Stop();
        View?.Dispose();
    }
}
