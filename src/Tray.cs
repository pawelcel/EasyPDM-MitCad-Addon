using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using static EasyPDM.MitCad.Texts;

namespace EasyPDM.MitCad;

// The icon in the system tray and its menu.
sealed class Tray : Application, IAsk
{
    static Uri IconUri => new("avares://easypdm-mitcad/icon.png");
    readonly NativeMenu _menu = new();
    TrayIcon? _icon;
    Transfer _transfer = null!;
    string? _busy;

    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        _transfer = new Transfer(this);
        _icon = new TrayIcon { Icon = new WindowIcon(AssetLoader.Open(IconUri)), ToolTipText = "EasyPDM for MitCad", Menu = _menu, IsVisible = true };
        // Windows shows the menu on the right button only; the left one is what people try first.
        TrayIcon.SetIcons(this, [_icon]);
        Fill();
        base.OnFrameworkInitializationCompleted();
    }

    void Fill()
    {
        var c = Config.Load();
        var signedIn = c.Token is not null;
        _menu.Items.Clear();
        void Line() => _menu.Items.Add(new NativeMenuItemSeparator());
        void Add(string text, Func<Task<string?>> action, bool enabled = true, bool always = false)
        {
            var item = new NativeMenuItem(text) { IsEnabled = enabled && (always || _busy is null) };
            item.Click += (_, _) => _ = Run(text, action, always);
            _menu.Items.Add(item);
        }

        if (_busy is not null) { _menu.Items.Add(new NativeMenuItem(_busy) { IsEnabled = false }); Line(); }
        Add(c.Candidate ? T("Upload as a candidate", "Wyślij jako kandydata", "Als Kandidat hochladen") : T("Upload", "Wyślij", "Hochladen"),
            async () => await _transfer.Upload(candidate: Config.Load().Candidate), signedIn);
        Add(T("Download", "Pobierz", "Herunterladen"), async () => await _transfer.Download(), signedIn);
        Add(T("Report a problem", "Zgłoś problem", "Problem melden"), async () => await _transfer.Report(), signedIn);
        // Which item it is, and whose lock, is known only once MitCad and the server are asked: one entry for both ways.
        Add(T("Lock / release lock", "Zablokuj / zwolnij", "Sperren / freigeben"), async () => await _transfer.Lock(), signedIn);
        // On: Upload leaves the item as it is and puts the design beside it, for the project's lead to pick.
        Add((c.Candidate ? "✓ " : "") + T("Candidate", "Kandydat", "Kandidat"), () => { Config.Change(x => x.Candidate = !x.Candidate); return Task.FromResult<string?>(null); });
        Add(T("Folder…", "Folder…", "Ordner…"), ChooseFolder);
        Line();
        if (signedIn) Add(T($"Log out ({c.DisplayName})", $"Wyloguj ({c.DisplayName})", $"Abmelden ({c.DisplayName})"), async () => await Session.Logout());
        else Add(T("Log in…", "Zaloguj…", "Anmelden…"), Login);
        Line();
        Add(T("MitCad program…", "Program MitCad…", "MitCad-Programm…"), ChooseMitCad);
        Add((Autostart.On ? "✓ " : "") + T("Start with the computer", "Uruchamiaj z komputerem", "Mit dem Computer starten"), () => Task.FromResult<string?>(Autostart.Set(!Autostart.On)));
        Add(T("Show the log", "Pokaż dziennik", "Protokoll anzeigen"), () => { Browser.Open(Log.FilePath); return Task.FromResult<string?>(null); }, always: true);
        Add(T("Quit", "Zakończ", "Beenden"), () => { (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown(); return Task.FromResult<string?>(null); }, always: true);
    }

    async Task Run(string what, Func<Task<string?>> action, bool always)
    {
        if (_busy is not null && !always) return;
        Log.Write($"> {what}");
        if (!always) { _busy = what.TrimEnd('…') + "…"; Fill(); }
        try
        {
            // Off the window thread: a long upload must not freeze the menu. Questions come back to
            // it by themselves (OnWindowThread).
            if (await Task.Run(action) is { } message) Notice.Show(true, message);
        }
        catch (Exception e)
        {
            if (Program.Explain(e) is { } message) Notice.Show(false, message);
            else
            {
                Log.Write(e.ToString());
                Notice.Show(false, T("Unexpected error: ", "Nieoczekiwany błąd: ", "Unerwarteter Fehler: ") + e.Message);
            }
        }
        finally { if (!always) _busy = null; Fill(); }
    }

    // ---- windows

    static Task<T?> OnWindowThread<T>(Func<Task<T?>> show) => Dispatcher.UIThread.InvokeAsync(show);

    // A question with an optional line of text and one button per answer; null when it is closed.
    static Task<(int Button, string Text)?> Question(string title, string text, string? input, string? hint, params string[] buttons)
    {
        var done = new TaskCompletionSource<(int, string)?>();
        var box = new TextBox { Text = input ?? "", PlaceholderText = hint, IsVisible = input is not null, Margin = new Thickness(0, 12, 0, 0) };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 16, 0, 0) };
        var window = new Window
        {
            Title = "EasyPDM – " + title, Width = 460, SizeToContent = SizeToContent.Height, CanResize = false, Topmost = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Icon = new WindowIcon(AssetLoader.Open(IconUri)),
            Content = new StackPanel { Margin = new Thickness(20), Children = { new TextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap }, box, row } },
        };
        for (var i = 0; i < buttons.Length; i++)
        {
            var n = i;
            var b = new Button { Content = buttons[i], IsDefault = i == 0 };
            if (i == 0) b.Classes.Add("accent");
            b.Click += (_, _) => { done.TrySetResult((n, box.Text ?? "")); window.Close(); };
            row.Children.Add(b);
        }
        window.Closed += (_, _) => done.TrySetResult(null);
        window.Opened += (_, _) => { window.Activate(); if (input is not null) box.Focus(); };
        window.Show();
        return done.Task;
    }

    static string Cancel => T("Cancel", "Anuluj", "Abbrechen");

    public async Task<string?> RevisionComment(string record) =>
        await OnWindowThread<(int Button, string Text)?>(async () => await Question(T("New revision", "Nowa rewizja", "Neue Revision"),
            T($"{record} is released. Uploading starts a new revision; say what changes.", $"{record} jest wydany. Wysłanie rozpoczyna nową rewizję; napisz, co się zmienia.", $"{record} ist freigegeben. Das Hochladen beginnt eine neue Revision; schreiben Sie, was sich ändert."),
            "", T("What changes", "Co się zmienia", "Was sich ändert"), T("Start the revision", "Rozpocznij rewizję", "Revision beginnen"), Cancel)) is { Button: 0 } answer ? answer.Text : null;

    public async Task<bool?> SameItem(string record, string oldFile, string newFile) =>
        (await OnWindowThread<(int Button, string Text)?>(async () => await Question(T("Which item?", "Który element?", "Welches Element?"),
            T($"This design was uploaded as {record} from {oldFile}. The open file is {newFile}.", $"Ten projekt wysłano jako {record} z pliku {oldFile}. Otwarty plik to {newFile}.", $"Diese Konstruktion wurde als {record} aus {oldFile} hochgeladen. Geöffnet ist {newFile}."),
            null, null, T("New version of it", "Nowa wersja tego elementu", "Neue Version davon"), T("A separate item", "Osobny element", "Eigenes Element"), Cancel)))?.Button switch { 0 => true, 1 => false, _ => null };

    async Task<string?> Login()
    {
        var answer = await OnWindowThread<(int Button, string Text)?>(async () => await Question(T("Log in", "Logowanie", "Anmeldung"),
            T("Address of your EasyPDM server. The sign-in is then approved in the browser.", "Adres Twojego serwera EasyPDM. Logowanie zatwierdza się potem w przeglądarce.", "Adresse Ihres EasyPDM-Servers. Die Anmeldung wird dann im Browser bestätigt."),
            Config.Load().Server ?? "", "http://192.168.1.10:5000", T("Log in", "Zaloguj", "Anmelden"), Cancel));
        return answer is { Button: 0 } a ? await Session.Login(a.Text, code => Notice.Show(true, T("Code in the browser: ", "Kod w przeglądarce: ", "Code im Browser: ") + code)) : null;
    }

    // The system's own pickers need a window to belong to.
    static async Task<string?> Pick(Func<IStorageProvider, Task<IStorageItem?>> pick) => await OnWindowThread(async () =>
    {
        var owner = new Window { Width = 1, Height = 1, WindowDecorations = WindowDecorations.None, ShowInTaskbar = false, Opacity = 0, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        owner.Show();
        try { return (await pick(owner.StorageProvider))?.TryGetLocalPath(); }
        finally { owner.Close(); }
    });

    static async Task<string?> ChooseFolder()
    {
        var now = Config.Load().Folder;
        var folder = await Pick(async s => (await s.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = T("Where downloaded designs go", "Gdzie trafiają pobrane projekty", "Wohin heruntergeladene Konstruktionen kommen"),
            SuggestedStartLocation = now is null ? null : await s.TryGetFolderFromPathAsync(now),
        })).FirstOrDefault());
        return folder is null ? null : Folders.Choose(folder);
    }

    static async Task<string?> ChooseMitCad()
    {
        var file = await Pick(async s => (await s.OpenFilePickerAsync(new FilePickerOpenOptions { Title = T("The MitCad program", "Program MitCad", "Das MitCad-Programm") })).FirstOrDefault());
        if (file is null) return null;
        if (MitCadProgram.At(file) is null) throw new UserException(T($"{Path.GetFileName(file)} is not MitCad.", $"{Path.GetFileName(file)} to nie MitCad.", $"{Path.GetFileName(file)} ist nicht MitCad."));
        Config.Change(c => c.MitCad = file);
        return T($"MitCad: {file}", $"MitCad: {file}", $"MitCad: {file}");
    }
}
