using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PCOptimizer.Services;
using PCOptimizer.Windows;

namespace PCOptimizer.Views;

public partial class SettingsView : UserControl
{
    void OpenStudio(object sender,RoutedEventArgs e)=>(Window.GetWindow(this) as MainWindow)?.Navigate("studio");

    private AppSettings S => AppSettings.Current;

    private void MotionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MotionBox.SelectedIndex < 0 || MotionBox.SelectedIndex == AppSettings.Current.MotionMode) return;
        AppSettings.Current.MotionMode = MotionBox.SelectedIndex;
        AppSettings.Current.Save();
    }
    private void MakeShortcut(object sender,RoutedEventArgs e){
        try{
            var folder=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string file=System.IO.Path.Combine(folder,"FusionDeck "+BuildInfo.Version+".lnk");
            if(System.IO.File.Exists(file)){Status.Text="This version already has a desktop shortcut.";return;}
            var icon=System.IO.Path.Combine(AppSettings.Folder,"PCOptimizer-"+BuildInfo.Version+".ico");
            System.IO.Directory.CreateDirectory(AppSettings.Folder);
            using(var src=Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"))!.Stream)
            using(var dest=System.IO.File.Create(icon))src.CopyTo(dest);
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true)!)!;
            dynamic link=shell.CreateShortcut(file);
            link.TargetPath=BuildInfo.Location;
            link.WorkingDirectory=System.IO.Path.GetDirectoryName(BuildInfo.Location);
            link.IconLocation=icon+",0";
            link.Save();
            Status.Text="Created "+file;
        }catch(Exception ex){Status.Text=ex.Message;}
    }
    private void FileStartupChanged(object sender,RoutedEventArgs e){
        if(SkinDialog.Show(Window.GetWindow(this),FileStartup.IsChecked==true?"Enable weekly automatic review of your user folder while idle on AC power?":"Disable automatic file review and stop any automatic scan?","File review",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes){
            FileStartup.IsChecked=S.AutoFileReview;
            return;
        }
        S.AutoFileReview=FileStartup.IsChecked==true;S.Save();
        if(S.AutoFileReview||S.FileReviewOnAC)DiskScans.Startup();else DiskScans.StopAutomatic();
    }
    public SettingsView()
    {
        InitializeComponent(); FileStartup.IsChecked=S.AutoFileReview; BuildLabel.Text=BuildInfo.Label; BuildPath.Text=BuildInfo.Location; MotionBox.SelectedIndex = AppSettings.Current.MotionMode;
        BackgroundBox.IsChecked = S.RunInBackground;
        UpdAuto.IsChecked = S.AutoCheckComponents;
        UpdNote.Text = S.LastComponentCheck == default ? "Not checked yet." : $"Last checked {S.LastComponentCheck:g}.";
        GadgetBox.IsChecked = App.Instance.GadgetVisible;
        HkGadget.Text = S.HotkeyGadget; HkOpen.Text = S.HotkeyOpen; HkVault.Text = S.HotkeyVault; HkClick.Text = S.HotkeyClickThrough;
        ClickThroughBox.IsChecked = S.GadgetClickThrough;
        App.Instance.ClickThroughChanged += SyncClickThrough;
        Unloaded += (_, _) => App.Instance.ClickThroughChanged -= SyncClickThrough;
        Email.Text = S.RegisteredEmail; SmtpHost.Text = S.SmtpHost; SmtpPort.Text = S.SmtpPort.ToString(); SmtpUser.Text = S.SmtpUser;
        UseSmtp.IsChecked = S.SmtpPasswordProtected.Length > 0 || !GoogleAccount.SignedIn;
        ShowEmailRoute();
        SmtpPass.Password = S.SmtpPassword;
        SetupThemeAndGadget();
        HomeGaugesBox.IsChecked = S.HomeGauges;
        ZoomSlider.Value = Math.Round(S.UiScale * 100); ZoomText.Text = $"{ZoomSlider.Value:0} %";
        MainWindow.ZoomChanged += SyncZoom;
        Unloaded += (_, _) => MainWindow.ZoomChanged -= SyncZoom;
        Loaded += async (_, _) =>
        {
            MainWindow.ZoomChanged -= SyncZoom; MainWindow.ZoomChanged += SyncZoom;
            GadgetBox.IsChecked = App.Instance.GadgetVisible;
            App.Instance.ClickThroughChanged -= SyncClickThrough; App.Instance.ClickThroughChanged += SyncClickThrough;
            SyncClickThrough();
            foreach(var choice in GadgetItemsPanel.Children.OfType<CheckBox>())
                choice.IsChecked=S.GadgetItems.Contains((string)choice.Tag);
            AutoStartBox.IsChecked = await AutoStart.IsEnabledAsync();
        };
    }

    private async void AutoStart_Click(object sender, RoutedEventArgs e)
    {
        bool on = AutoStartBox.IsChecked == true;
        if (on)
        {
            var (ok, msg) = await AutoStart.EnableAsync();
            Status.Text = msg;
            if (!ok) AutoStartBox.IsChecked = false;
            S.AutoStart = ok;
        }
        else
        {
            await AutoStart.DisableAsync();
            S.AutoStart = false;
            Status.Text = "FusionDeck will no longer start with Windows.";
        }
        S.Save();
    }

    private void Background_Click(object sender, RoutedEventArgs e)
    {
        S.RunInBackground = BackgroundBox.IsChecked == true;
        S.Save();
        Status.Text = S.RunInBackground ? "Closing the window keeps the app in the tray." : "Closing the window exits the app (network popups stop until you reopen it).";
    }

    // ---------- theme ----------

    private void ShortText_Click(object sender, RoutedEventArgs e)
    {
        S.ShortExplanations = ShortTextBox.IsChecked == true; S.Save();
        Status.Text = "Applies to pages opened from now on (all of them after a restart).";
    }

    private void HideUnsupported_Click(object sender, RoutedEventArgs e)
    {
        S.HideUnsupported = HideUnsupportedBox.IsChecked == true; S.Save();
        (Window.GetWindow(this) as MainWindow)?.ReloadPages("asus");
        Status.Text = S.HideUnsupported ? "Unsupported features are now hidden." : "Unsupported features are shown greyed out.";
    }

    private bool _checking;
    private async void DesignCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_checking || Window.GetWindow(this) is not MainWindow w) return;
        string mode = (sender as FrameworkElement)?.Tag as string ?? "";
        bool all = mode == "all", every = mode == "every";
        _checking = true;
        try
        {
            var zip = await DesignCheck.RunAsync(w, all, m => SkinStatus.Text = (every ? "Capturing: " : "Design check: ") + m, every);
            SkinStatus.Text = $"Design check saved: {zip}";
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{zip}\"");
        }
        catch (Exception ex) { SkinStatus.Text = "Design check failed: " + ex.Message; }
        finally { _checking = false; }
    }

    private void SetupSkins()
    {
        ShortTextBox.IsChecked = S.ShortExplanations;
        HideUnsupportedBox.IsChecked = S.HideUnsupported;
        SkinChoices.Children.Clear();
        string selected = _pickedSkin ?? SkinService.Current.Name;
        foreach (var sk in SkinService.Available)
        {
            var glyph = new TextBlock { Text = sk.Glyph, FontSize = 18, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Top };
            glyph.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            glyph.SetResourceReference(TextBlock.ForegroundProperty, "AccentLightBrush");
            var desc = new TextBlock { Text = sk.Desc, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
            desc.SetResourceReference(TextBlock.ForegroundProperty, "SubTextBrush");
            var text = new StackPanel();
            string tag = sk.Name == SkinService.Current.Name ? "  (current)" : sk.File != null ? "  (installed)" : "";
            text.Children.Add(new TextBlock { Text = sk.Name + tag, FontWeight = FontWeights.SemiBold, FontSize = 14 });
            text.Children.Add(desc);
            var row = new DockPanel();
            DockPanel.SetDock(glyph, Dock.Left);
            row.Children.Add(glyph); row.Children.Add(text);
            var rb = new RadioButton { GroupName = "skin", Content = row, Tag = sk.Name, IsChecked = sk.Name == selected, VerticalContentAlignment = VerticalAlignment.Top };
            rb.Checked += (_, _) => { _pickedSkin = (string)rb.Tag; ShowSkinButtons(); };
            var card = new Border { Width = 260, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(10, 8, 10, 8), BorderThickness = new Thickness(1), Child = rb };
            card.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            card.SetResourceReference(Border.CornerRadiusProperty, "PanelRadius");
            SkinChoices.Children.Add(card);
        }
        _loadingGadgetSkin = true;
        GadgetSkinBox.Items.Clear();
        GadgetSkinBox.Items.Add("Same as the app");
        foreach (var sk in SkinService.Available) GadgetSkinBox.Items.Add(sk.Name);
        GadgetSkinBox.SelectedItem = string.IsNullOrEmpty(S.GadgetSkin) || !SkinService.Available.Any(x => x.Name == S.GadgetSkin) ? "Same as the app" : S.GadgetSkin;
        _loadingGadgetSkin = false;
        ShowSkinButtons();
    }

    private string? _pickedSkin;
    private bool _loadingGadgetSkin;

    private SkinService.Skin PickedSkin => SkinService.Find(_pickedSkin ?? SkinService.Current.Name);

    private void ShowSkinButtons() => RemoveSkinBtn.IsEnabled = PickedSkin.File != null && PickedSkin.Name != SkinService.Current.Name;

    private void ApplySkin_Click(object sender, RoutedEventArgs e)
    {
        var pick = PickedSkin.Name;
        if (pick == SkinService.Current.Name) { Status.Text = "That's the skin you have now."; return; }
        S.Skin = pick; S.Save();
        ActivityLog.Add("Settings", $"Skin → {pick}");
        App.Instance.Restart();
    }

    private void InstallSkin_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "FusionDeck skin (*.pcskin)|*.pcskin|JSON (*.json)|*.json", Title = "Install a skin" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        SkinService.Skin skin;
        try { skin = SkinFiles.Read(dlg.FileName); }
        catch (Exception ex) { SkinStatus.Text = "Can't install this file: " + ex.Message; return; }
        bool replaces = SkinService.Available.Any(x => x.Name.Equals(skin.Name, StringComparison.OrdinalIgnoreCase));
        if (SkinDialog.Show(Window.GetWindow(this),
                $"Install the skin \"{skin.Name}\"?\n\n{skin.Desc}\n\nMenu: {skin.Nav}, font: {skin.Font.Split(',')[0]}.\n" +
                "A skin file only holds colours, shapes and a font name – it can't run anything." +
                (replaces ? "\n\nAn installed skin with this name is replaced." : ""),
                "Install skin", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            var installed = SkinFiles.Install(dlg.FileName);
            SkinService.Available.RemoveAll(x => x.Name.Equals(installed.Name, StringComparison.OrdinalIgnoreCase));
            SkinService.Available.Add(installed);
            _pickedSkin = installed.Name;
            ActivityLog.Add("Settings", $"Installed skin {installed.Name}");
            SetupSkins();
            SkinStatus.Text = $"Installed \"{installed.Name}\". Press Apply skin to use it.";
        }
        catch (Exception ex) { SkinStatus.Text = "Couldn't install: " + ex.Message; }
    }

    private void ExportSkin_Click(object sender, RoutedEventArgs e)
    {
        var sk = PickedSkin;
        var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "FusionDeck skin (*.pcskin)|*.pcskin", FileName = sk.Name + " (my copy).pcskin", Title = "Export skin" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            var doc = SkinFiles.ToDoc(sk);
            if (SkinService.IsBuiltIn(doc.Name)) doc.Name += " (my copy)"; // so it can be installed after editing
            System.IO.File.WriteAllText(dlg.FileName, System.Text.Json.JsonSerializer.Serialize(doc, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            SkinStatus.Text = $"Saved {System.IO.Path.GetFileName(dlg.FileName)}. Open it in Notepad, change the colours / corners / menu, then Install skin.";
        }
        catch (Exception ex) { SkinStatus.Text = "Couldn't save: " + ex.Message; }
    }

    private void RemoveSkin_Click(object sender, RoutedEventArgs e)
    {
        var sk = PickedSkin;
        if (sk.File == null || sk.Name == SkinService.Current.Name) return;
        if (SkinDialog.Show(Window.GetWindow(this), $"Remove the installed skin \"{sk.Name}\"?", "Remove skin", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            SkinFiles.Remove(sk);
            SkinService.Available.Remove(sk);
            if (S.GadgetSkin == sk.Name) { S.GadgetSkin = ""; S.Save(); App.Instance.ReloadGadget(); }
            _pickedSkin = null;
            ActivityLog.Add("Settings", $"Removed skin {sk.Name}");
            SetupSkins();
            SkinStatus.Text = $"Removed \"{sk.Name}\".";
        }
        catch (Exception ex) { SkinStatus.Text = "Couldn't remove: " + ex.Message; }
    }

    private void GadgetSkin_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingGadgetSkin || GadgetSkinBox.SelectedItem is not string name) return;
        var value = name == "Same as the app" ? "" : name;
        if (value == S.GadgetSkin) return;
        S.GadgetSkin = value; S.Save();
        App.Instance.ReloadGadget();
    }

    private void SetupThemeAndGadget()
    {
        SetupSkins();
        foreach (var t in ThemeService.Themes) ThemeBox.Items.Add(t);
        ThemeBox.SelectedItem = ThemeService.Themes.Contains(S.Theme) ? S.Theme : "Dark";
        foreach (var a in ThemeService.Accents)
        {
            AccentBox.Items.Add(a.Name);
            var sw = new Button
            {
                Width = 28, Height = 28, MinHeight = 28, Padding = new Thickness(0), Margin = new Thickness(0, 0, 6, 0), ToolTip = a.Name, Tag = a.Name,
                Background = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(a.Accent)),
            };
            sw.Click += (_, _) => AccentBox.SelectedItem = (string)sw.Tag;
            AccentSwatches.Children.Add(sw);
        }
        AccentBox.SelectedItem = ThemeService.Accents.Any(a => a.Name == S.Accent) ? S.Accent : "Blue";

        GCompactBox.IsChecked = S.GadgetCompact;
        ShowLock();
        foreach (var (id, _, name) in GadgetWindow.AllItems)
        {
            var cb = new CheckBox { Content = name, Tag = id, IsChecked = S.GadgetItems.Contains(id), Margin = new Thickness(0, 0, 16, 6), MinWidth = 200 };
            cb.Click += GadgetItem_Click;
            GadgetItemsPanel.Children.Add(cb);
        }
    }

    private void ApplyTheme_Click(object sender, RoutedEventArgs e)
    {
        var theme = ThemeBox.SelectedItem as string ?? "Dark";
        var accent = AccentBox.SelectedItem as string ?? "Blue";
        if (theme == S.Theme && accent == S.Accent) { Status.Text = "That's the theme you have now."; return; }
        S.Theme = theme; S.Accent = accent; S.Save();
        ActivityLog.Add("Settings", $"Theme → {theme}, {accent}");
        App.Instance.Restart();
    }

    // ---------- gadget look ----------

    private void HomeGauges_Click(object sender, RoutedEventArgs e)
    {
        S.HomeGauges = HomeGaugesBox.IsChecked == true; S.Save();
        (Window.GetWindow(this) as MainWindow)?.ReloadPages("dashboard"); // rebuilt the next time it opens
        Status.Text = S.HomeGauges ? "The Dashboard now shows the three gauges." : "The Dashboard now shows the health card and tiles.";
    }

    private bool _syncingZoom;

    private void SyncZoom()
    {
        _syncingZoom = true;
        ZoomSlider.Value = Math.Round(S.UiScale * 100); ZoomText.Text = $"{S.UiScale * 100:0} %";
        _syncingZoom = false;
    }

    private void Zoom_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ZoomText == null || _syncingZoom || !IsLoaded) return;
        ZoomText.Text = $"{ZoomSlider.Value:0} %";
        (Window.GetWindow(this) as MainWindow)?.SetZoom(ZoomSlider.Value / 100);
    }

    private void ZoomReset_Click(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.SetZoom(1.0);

    private void GCompact_Click(object sender, RoutedEventArgs e)
    {
        S.GadgetCompact = GCompactBox.IsChecked == true;
        S.Save();
        App.Instance.ApplyGadgetSettings();
    }

    // ---------- app lock ----------

    private void ShowLock()
    {
        LockState.Text = AppLock.Enabled ? "🔒 On – a password is needed to open the window." : "Off – anyone at this PC can open FusionDeck.";
        LockSetBtn.Content = AppLock.Enabled ? "Change password…" : "Set password…";
        LockRemoveBtn.Visibility = AppLock.Enabled ? Visibility.Visible : Visibility.Collapsed;
        LockOnHideBox.IsChecked = S.AppLockOnHide;
        LockOnHideBox.Visibility = LockRemoveBtn.Visibility;
    }

    private void LockSet_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        if (AppLock.Enabled)
        {
            var old = Windows.InputDialog.Ask(owner, "App lock", "Current app password:");
            if (old == null) return;
            if (!AppLock.Check(old)) { Status.Text = "That isn't the current app password – nothing changed."; return; }
        }
        var pw = Windows.InputDialog.Ask(owner, "App lock", "New password for opening FusionDeck (at least 8 characters, type it twice):", Windows.InputDialog.Kind.NewPassword);
        if (pw == null) return;
        AppLock.SetPassword(pw);
        Status.Text = "App lock is on. You'll be asked for this password next time the window opens.";
        ShowLock();
    }

    private void LockRemove_Click(object sender, RoutedEventArgs e)
    {
        var old = Windows.InputDialog.Ask(Window.GetWindow(this), "Remove app lock", "Type the app password to turn the lock off:");
        if (old == null) return;
        if (!AppLock.Check(old)) { Status.Text = "Wrong password – the lock stays on."; return; }
        AppLock.Remove();
        Status.Text = "App lock removed.";
        ShowLock();
    }

    private void LockOnHide_Click(object sender, RoutedEventArgs e)
    {
        S.AppLockOnHide = LockOnHideBox.IsChecked == true;
        S.Save();
    }

    private void GadgetItem_Click(object sender, RoutedEventArgs e)
    {
        // keep the order of AllItems so the gadget always looks the same
        var on = GadgetItemsPanel.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
        S.GadgetItems = on;
        S.Save();
        App.Instance.ApplyGadgetSettings();
        Status.Text = on.Count == 0 ? "The gadget is empty now – tick something to show." : $"Gadget shows: {string.Join(", ", on)}.";
    }

    private void Gadget_Click(object sender, RoutedEventArgs e) => App.Instance.SetGadgetVisible(GadgetBox.IsChecked == true);

    private void ClickThrough_Click(object sender, RoutedEventArgs e)
    {
        App.Instance.SetGadgetClickThrough(ClickThroughBox.IsChecked == true);
        GadgetBox.IsChecked = App.Instance.GadgetVisible;
    }

    private void SyncClickThrough() => ClickThroughBox.IsChecked = S.GadgetClickThrough;

    private void Capture(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var m = Keyboard.Modifiers;
        bool strong = (m & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0;
        // Tab / Shift+Tab / Esc keep moving focus as usual, so the keyboard is never stuck in this box.
        if (!strong && key is Key.Tab or Key.Escape) return;
        e.Handled = true;
        if (!strong && key is Key.Back or Key.Delete) { ((TextBox)sender).Text = ""; return; }
        if (!strong) return; // a hotkey needs Ctrl, Alt or Win
        var combo = HotkeyService.Describe(e);
        if (combo != null) ((TextBox)sender).Text = combo;
    }

    private void SaveHotkeys_Click(object sender, RoutedEventArgs e)
    {
        var all = new[] { HkGadget.Text, HkOpen.Text, HkVault.Text, HkClick.Text };
        if (all.Distinct(StringComparer.OrdinalIgnoreCase).Count() < 4) { Status.Text = "Each hotkey must be different."; return; }
        var (g, o, v, c) = (S.HotkeyGadget, S.HotkeyOpen, S.HotkeyVault, S.HotkeyClickThrough);
        S.HotkeyGadget = HkGadget.Text; S.HotkeyOpen = HkOpen.Text; S.HotkeyVault = HkVault.Text; S.HotkeyClickThrough = HkClick.Text;
        var errors = App.Instance.RegisterHotkeys();
        if (errors.Length > 0)
        {
            (S.HotkeyGadget, S.HotkeyOpen, S.HotkeyVault, S.HotkeyClickThrough) = (g, o, v, c); // roll back
            App.Instance.RegisterHotkeys();
            HkGadget.Text = g; HkOpen.Text = o; HkVault.Text = v; HkClick.Text = c;
            Status.Text = errors;
            return;
        }
        S.Save();
        Status.Text = "Hotkeys saved. Tip: \"Email me my recovery details\" sends them to you in case you forget.";
    }

    private void SaveEmail_Click(object sender, RoutedEventArgs e)
    {
        var newEmail = Email.Text.Trim();
        if (!newEmail.Contains('@')) { Status.Text = "Enter a valid email address."; return; }
        if (!int.TryParse(SmtpPort.Text, out var port)) port = 587;

        // Changing where recovery secrets go must not be possible without the vault password.
        bool emailChanged = !newEmail.Equals(S.RegisteredEmail, StringComparison.OrdinalIgnoreCase) && S.RegisteredEmail.Length > 0;
        if (emailChanged && VaultService.Exists)
        {
            var pw = InputDialog.Ask(Window.GetWindow(this), "Confirm", "Enter your vault password to change the registered email:");
            if (pw == null) return;
            if (!VaultService.CheckPassword(pw)) { Status.Text = "Wrong vault password – email not changed."; return; }
        }
        S.RegisteredEmail = newEmail;
        S.SmtpHost = SmtpHost.Text.Trim();
        S.SmtpPort = port;
        S.SmtpUser = SmtpUser.Text.Trim().Length > 0 ? SmtpUser.Text.Trim() : newEmail;
        if (UseSmtp.IsChecked == true) S.SmtpPassword = SmtpPass.Password; else S.SmtpPasswordProtected = "";
        S.Save();
        SmtpUser.Text = S.SmtpUser;
        ActivityLog.Add("Settings", "Registered email updated");
        Status.Text = EmailService.IsConfigured ? $"Email settings saved – mail goes {EmailService.Route}. Press \"Send test email\" to check." : "Saved, but nothing can send mail yet: sign in with Google or fill in SMTP.";
    }

    private void ShowEmailRoute()
    {
        var g = S.Google;
        GoogleState.Text = g.SignedIn
            ? (GoogleAccount.CanSendMail ? $"✔ Signed in with Google as {g.Email} – recovery mail is sent from this account." : $"Signed in as {g.Email}, but Gmail sending wasn't allowed – sign in again and leave \"Send email on your behalf\" ticked.")
            : "Not signed in with Google.";
        GoogleOutBtn.IsEnabled = g.SignedIn;
        SmtpPanel.Visibility = UseSmtp.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UseSmtp_Click(object sender, RoutedEventArgs e) => ShowEmailRoute();

    private void GoogleSignIn_Click(object sender, RoutedEventArgs e)
    {
        new BackupWindow("accounts") { Owner = Window.GetWindow(this) }.ShowDialog();
        if (S.Google.SignedIn && S.RegisteredEmail.Length == 0)
        {
            S.RegisteredEmail = S.Google.Email; // first setup: recovery mail goes to the same account (no vault password needed: nothing was registered before)
            S.Save();
            Email.Text = S.RegisteredEmail;
        }
        ShowEmailRoute();
        Status.Text = S.Google.SignedIn ? "Signed in. Press \"Send test email\" to check it." : "";
    }

    private void GoogleSignOut_Click(object sender, RoutedEventArgs e)
    {
        GoogleAccount.SignOut();
        ShowEmailRoute();
        Status.Text = "Signed out of Google." + (EmailService.IsConfigured ? " Recovery mail now goes via SMTP." : " Recovery email isn't set up any more.");
    }

    private async void TestEmail_Click(object sender, RoutedEventArgs e)
    {
        Status.Text = "Sending…";
        var (ok, msg) = await EmailService.SendAsync("FusionDeck – test email", "Email recovery is working.");
        Status.Text = ok ? $"Test email sent to {S.RegisteredEmail}." : "Failed: " + msg;
    }

    private async void SendRecovery_Click(object sender, RoutedEventArgs e)
    {
        Status.Text = "Sending…";
        var (ok, msg) = await EmailService.SendRecoveryDetailsAsync();
        Status.Text = ok ? $"Recovery details sent to {S.RegisteredEmail}." : "Failed: " + msg;
    }

    // ---------- component updates ----------

    private void UpdAuto_Click(object sender, RoutedEventArgs e) { S.AutoCheckComponents = UpdAuto.IsChecked == true; S.Save(); }

    private async void UpdCheck_Click(object sender, RoutedEventArgs e) => await CheckUpdates();

    public async Task CheckUpdates()
    {
        UpdCheckBtn.IsEnabled = false;
        UpdNote.Text = "Checking torproject.org, wireguard.com…";
        try
        {
            var list = await ComponentUpdates.CheckAsync();
            UpdList.ItemsSource = list;
            int n = list.Count(c => c.ShowUpdate);
            UpdNote.Text = n == 0 ? $"Everything installed is up to date. (Checked {DateTime.Now:t}.)" : $"{n} update(s) available – press Update next to it.";
        }
        catch (Exception ex) { UpdNote.Text = "Couldn't check: " + ex.Message; }
        UpdCheckBtn.IsEnabled = true;
    }

    private async void UpdOne_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not Component c) return;
        ((Button)sender).IsEnabled = false;
        try { UpdNote.Text = await ComponentUpdates.UpdateAsync(c, new Progress<string>(m => UpdNote.Text = m)); }
        catch (Exception ex) { UpdNote.Text = $"{c.Name}: update failed – {ex.Message}"; }
        var msg = UpdNote.Text;
        await CheckUpdates();
        UpdNote.Text = msg;
    }
}
