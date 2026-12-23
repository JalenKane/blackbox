using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Blackbox.App.Studio;
using Blackbox.Core;

namespace Blackbox.App;

/// <summary>Shown once, until this PC has signed in.</summary>
public sealed class SignInWindow : Window
{
    public SignInWindow()
    {
        Title = "STXCORE";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Ui.Brush("#08090C");
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Display, Segoe UI");
        Ui.DarkTitle(this);

        TextBox name = new() { Height = 36, MaxLength = 24, Padding = new Thickness(10, 0, 10, 0), VerticalContentAlignment = VerticalAlignment.Center };
        PasswordBox password = new() { Height = 36, MaxLength = 100, Padding = new Thickness(8), Background = Ui.Brush("#171C29"), Foreground = Ui.Text, BorderBrush = Ui.Line };
        var note = Ui.Label("", 12, Ui.Warn);
        var busy = false;

        async void Go(bool create)
        {
            if (busy) return;
            var who = name.Text.Trim();
            if (who.Length < 3) { note.Text = "Usernames are at least 3 characters."; return; }
            if (password.Password.Length < 8) { note.Text = "Passwords are at least 8 characters."; return; }
            busy = true;
            note.Text = "One moment…";
            try
            {
                await Account.SignIn(who, password.Password, create);
                DialogResult = true;
            }
            catch (Exception e)
            {
                Log.Warn("Sign-in: " + e.Message);
                note.Text = e is AccountProblem ? e.Message : "Could not reach the sign-in service. Check your internet.";
            }
            busy = false;
        }
        password.KeyDown += (_, e) => { if (e.Key == Key.Enter) Go(false); };

        Content = new Border
        {
            Padding = new Thickness(26),
            Child = Ui.Stack(Ui.Label("Sign in to STXCORE", 20, bold: true),
                Ui.Label("You only do this once on this PC.", 12, Ui.Dim, margin: new Thickness(0, 0, 0, 14)),
                Ui.Label("Username"), name,
                Ui.Label("Password", margin: new Thickness(0, 10, 0, 2)), password,
                note,
                Ui.Row(Ui.Button("Sign in", () => Go(false), true, 38), Ui.Button("Create account", () => Go(true), false, 38)),
                Ui.Label("Creating an account stores your username, a scrambled form of your password, a random number for this PC, the app version and when you last used it. If you add friends, it also keeps your friends list, any profile picture you upload, a copy of your controller profiles (you can turn this off), profiles you send friends, your messages with friends (stored so they can be read later, not end-to-end encrypted) and, while you allow it, the game you are playing, which they can see. There is no password reset by email; the owner can give you a temporary password.", 11, Ui.Dim))
        };
        Loaded += (_, _) => name.Focus();
    }
}

public sealed class PasswordWindow : Window
{
    public PasswordWindow()
    {
        Title = "Change password";
        Width = 400;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Ui.Brush("#08090C");
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable Display, Segoe UI");
        Ui.DarkTitle(this);

        PasswordBox Box() => new() { Height = 36, MaxLength = 100, Padding = new Thickness(8), Background = Ui.Brush("#171C29"), Foreground = Ui.Text, BorderBrush = Ui.Line };
        PasswordBox current = Box(), next = Box(), again = Box();
        var note = Ui.Label("", 12, Ui.Warn);
        var busy = false;

        async void Save()
        {
            if (busy) return;
            if (next.Password.Length < 8) { note.Text = "Passwords are at least 8 characters."; return; }
            if (next.Password != again.Password) { note.Text = "The two new passwords are not the same."; return; }
            busy = true;
            note.Text = "One moment…";
            try
            {
                await Account.ChangePassword(current.Password, next.Password);
                Close();
                Dialog.Info("Your password was changed.", "Done");
            }
            catch (Exception e)
            {
                Log.Warn("Password: " + e.Message);
                note.Text = e is AccountProblem ? e.Message : "Could not reach the service. Check your internet.";
            }
            busy = false;
        }
        again.KeyDown += (_, e) => { if (e.Key == Key.Enter) Save(); };

        Content = new Border
        {
            Padding = new Thickness(24),
            Child = Ui.Stack(Ui.Label("Current password"), current,
                Ui.Label("New password", margin: new Thickness(0, 10, 0, 2)), next,
                Ui.Label("New password again", margin: new Thickness(0, 10, 0, 2)), again,
                note,
                Ui.Row(Ui.Button("Change password", Save, true, 38))),
        };
        Loaded += (_, _) => current.Focus();
    }
}

/// <summary>The owner's view: how many people installed, and the accounts.</summary>
public sealed class AdminPage : ScrollViewer
{
    private readonly WrapPanel _numbers = new();
    private readonly StackPanel _users = new();
    private readonly TextBlock _note = Ui.Label("", 12, Ui.Accent);
    private readonly TextBox _link = new() { Width = 360, Height = 36, MaxLength = 100, Padding = new Thickness(10, 0, 10, 0), VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 6) };
    private readonly TextBlock _linkNote = Ui.Label("", 12, Ui.Accent);

    private readonly WrapPanel _badges = new();
    private readonly WrapPanel _colors = new() { Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBox _badgeText = new() { Width = 220, Height = 36, MaxLength = 20, Padding = new Thickness(10, 0, 10, 0), VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 6) };
    private string _color = "#7C74FF";

    private static readonly string[] Colors = ["#7C74FF", "#3DA9FC", "#2FD4C4", "#4CD964", "#F2C55C", "#FF9F43", "#FF5C5C", "#FF6FB5", "#C77DFF", "#F2F4F8"];

    private void ShowColors()
    {
        _colors.Children.Clear();
        foreach (var color in Colors)
        {
            var swatch = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Margin = new Thickness(0, 0, 8, 0), Cursor = System.Windows.Input.Cursors.Hand,
                Background = Ui.Brush(color), BorderThickness = new Thickness(3), BorderBrush = Ui.Brush(color == _color ? "#FFFFFF" : "#232A3B")
            };
            swatch.MouseLeftButtonUp += (_, _) => { _color = color; ShowColors(); };
            _colors.Children.Add(swatch);
        }
    }

    private static Border Chip(Badge badge) => new()
    {
        Background = Ui.Brush("#33" + badge.Color[1..]), BorderBrush = Ui.Brush(badge.Color), BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 2, 8, 3), Margin = new Thickness(0, 0, 8, 0),
        VerticalAlignment = VerticalAlignment.Center, Child = Ui.Label(badge.Text, 11, Ui.Brush(badge.Color), bold: true)
    };

    private async Task Try(Func<Task> change)
    {
        try { await change(); await Load(); }
        catch (Exception e)
        {
            Log.Warn("Badge: " + e.Message);
            _note.Text = e is AccountProblem ? e.Message : "Could not reach the service.";
        }
    }

    public AdminPage()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Margin = new Thickness(26, 18, 8, 12);
        ShowColors();
        Content = Ui.Stack(Ui.Title("Admin", "Only your account sees this page."),
            _numbers, _note,
            Ui.Card(Ui.Stack(Ui.Heading("Support button"),
                Ui.Label("Paste your Ko-fi (or Buy Me a Coffee) page. A heart then appears at the top of the app for everyone. Leave it empty to hide it.", 12, Ui.Dim, margin: new Thickness(0, 0, 0, 8)),
                Ui.Row(_link, Ui.Button("Save", async () =>
                {
                    try
                    {
                        await Account.SetSupportLink(_link.Text.Trim());
                        _linkNote.Text = _link.Text.Trim().Length > 0 ? "Saved. It shows up in everyone's app shortly." : "The button is hidden.";
                    }
                    catch (Exception e) { Log.Warn("Support link: " + e.Message); _linkNote.Text = e is AccountProblem ? e.Message : "Could not reach the service."; }
                }, true, 36)), _linkNote)),
            Ui.Card(Ui.Stack(Ui.Heading("Badges"),
                Ui.Label("Type the badge's text, pick a colour, then give it to people with the Badges button beside their name. Their friends see it next to their name.", 12, Ui.Dim, margin: new Thickness(0, 0, 0, 8)),
                _colors,
                Ui.Row(_badgeText, Ui.Button("Create badge", () => _ = Try(async () =>
                {
                    await Account.CreateBadge(_badgeText.Text.Trim(), _color);
                    _badgeText.Text = "";
                }), true, 36)),
                _badges)),
            Ui.Card(Ui.Stack(Ui.Heading("Accounts"), _users)),
            Ui.Row(Ui.Button("Refresh", () => _ = Load())));
        IsVisibleChanged += (_, _) => { if (IsVisible) _ = Load(); };
    }

    private static UIElement Number(string label, int value) => new Border
    {
        Width = 190, Margin = new Thickness(0, 0, 14, 14), Padding = new Thickness(18, 12, 18, 14), CornerRadius = new CornerRadius(16),
        Background = Ui.Brush("#121622"), BorderBrush = Ui.Line, BorderThickness = new Thickness(1),
        Child = Ui.Stack(Ui.Label(value.ToString("N0"), 28, Ui.Accent, true), Ui.Label(label, 12, Ui.Dim))
    };

    private async Task Load()
    {
        try
        {
            var stats = await Account.Stats();
            _numbers.Children.Clear();
            _numbers.Children.Add(Number("PCs that installed", stats.Installs));
            _numbers.Children.Add(Number("Used today", stats.ActiveToday));
            _numbers.Children.Add(Number("Used this week", stats.ActiveWeek));
            _numbers.Children.Add(Number("Accounts", stats.Accounts));
            if (!_link.IsKeyboardFocused) _link.Text = stats.Support ?? "";
            var badges = stats.Badges ?? [];
            _badges.Children.Clear();
            foreach (var item in badges)
            {
                var remove = Ui.Button("Delete", () =>
                {
                    if (Dialog.Ask($"Delete the {item.Text} badge?", "It comes off everyone who has it.", "Delete", "Cancel", careful: true)) _ = Try(() => Account.DeleteBadge(item.Id));
                });
                var pair = Ui.Row(Chip(item), remove);
                pair.Margin = new Thickness(0, 6, 18, 0);
                _badges.Children.Add(pair);
            }
            _users.Children.Clear();
            if (stats.Users.Count == 0) _users.Children.Add(Ui.Label("No accounts yet.", 12, Ui.Dim));
            foreach (var user in stats.Users)
            {
                var seen = DateTimeOffset.FromUnixTimeSeconds(user.Seen).LocalDateTime;
                var reset = Ui.Button("Allow a new PC", () => _ = Act("reset", user.Name));
                reset.IsEnabled = user.Linked == 1;
                var delete = Ui.Button("Delete", () =>
                {
                    if (Dialog.Ask($"Delete {user.Name}?", "The account is removed and can't sign in again.", "Delete", "Cancel", careful: true)) _ = Act("delete", user.Name);
                });
                var password = Ui.Button("New password", () =>
                {
                    if (Dialog.Ask($"Give {user.Name} a new password?", "Their old one stops working. You get a temporary one to send them.", "Make one", "Cancel", careful: true)) _ = NewPassword(user.Name);
                });
                var has = stats.Supporters?.Contains(user.Name, StringComparer.OrdinalIgnoreCase) == true;
                var badge = Ui.Button(has ? "Remove badge" : "Give supporter badge", async () =>
                {
                    try { await Account.SetSupporter(user.Name, !has); await Load(); }
                    catch (Exception e) { Log.Warn("Badge: " + e.Message); _note.Text = e is AccountProblem ? e.Message : "Could not reach the service."; }
                });
                var holds = (stats.Holders ?? []).Where(h => h.Name.Equals(user.Name, StringComparison.OrdinalIgnoreCase)).Select(h => h.Badge).ToHashSet();
                Button give = null!;
                give = Ui.Button("Badges ▾", () =>
                {
                    var menu = new ContextMenu { PlacementTarget = give, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
                    if (badges.Count == 0) menu.Items.Add(new MenuItem { Header = "Create a badge above first", IsEnabled = false });
                    foreach (var item in badges)
                    {
                        var entry = new MenuItem { Header = item.Text, IsChecked = holds.Contains(item.Id) };
                        entry.Click += (_, _) => _ = Try(() => Account.GiveBadge(item.Id, user.Name, !holds.Contains(item.Id)));
                        menu.Items.Add(entry);
                    }
                    menu.IsOpen = true;
                });
                var buttons = user.Name.Equals(Account.Name, StringComparison.OrdinalIgnoreCase) ? Ui.Row(give, badge, reset) : Ui.Row(give, badge, password, reset, delete);
                var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
                DockPanel.SetDock(buttons, Dock.Right);
                row.Children.Add(buttons);
                row.Children.Add(Ui.Stack(Ui.Row(new UIElement[] { Ui.Label(user.Name + "  ", 13, bold: true) }.Concat(badges.Where(b => holds.Contains(b.Id)).Select(b => (UIElement)Chip(b))).ToArray()), Ui.Label($"Last used {seen:d MMM, HH:mm}", 11, Ui.Dim)));
                _users.Children.Add(row);
            }
            _note.Text = "";
        }
        catch (Exception e)
        {
            Log.Warn("Admin: " + e.Message);
            _note.Text = e is AccountProblem ? e.Message : "Could not reach the service.";
        }
    }

    private async Task NewPassword(string name)
    {
        try
        {
            var password = await Account.ResetPassword(name);
            if (Dialog.Ask($"Temporary password for {name}", $"{password}\n\nSend it to them. They sign in with it, then change it on the System page. It is not shown again.", "Copy", "Close"))
                Clipboard.SetText(password);
        }
        catch (Exception e)
        {
            Log.Warn("Admin: " + e.Message);
            _note.Text = e is AccountProblem ? e.Message : "Could not reach the service.";
        }
    }

    private async Task Act(string action, string name)
    {
        try { await Account.Manage(action, name); await Load(); }
        catch (Exception e)
        {
            Log.Warn("Admin: " + e.Message);
            _note.Text = e is AccountProblem ? e.Message : "Could not reach the service.";
        }
    }
}
