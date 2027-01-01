using GetIt_App.Services;
using GetIt_App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using Windows.System;

namespace GetIt_App;

public sealed partial class MainPage
{
    private readonly DispatcherTimer _schedule = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTime? _start;
    private bool _powerOff;
    private bool _converting;
    private readonly Dictionary<ProgressBar, (long Id, Storyboard? Animation)> _progress = [];

    private void SetupWorkspace()
    {
        var undo = new KeyboardAccelerator { Key = VirtualKey.Z, Modifiers = VirtualKeyModifiers.Control };
        undo.Invoked += (_, e) =>
        {
            if (UrlTextBox.FocusState != FocusState.Unfocused && UrlTextBox.Text.Length > 0) return;
            ViewModel.Undo();
            e.Handled = true;
        };
        KeyboardAccelerators.Add(undo);
        _schedule.Tick += (_, _) =>
        {
            if (_start is not DateTime at || DateTime.Now < at) return;
            ResetSchedule();
            if (ViewModel.CanStartDownloads) ViewModel.DownloadAllCommand.Execute(null);
            else
            {
                _powerOff = false;
                ResetSchedule();
                ViewModel.InputError = "Chegou o horário programado, mas não há itens prontos para iniciar.";
            }
        };
        ViewModel.RunEnded += HandleEnd;
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ViewModel.IsDownloadingAll) && ViewModel.IsDownloadingAll) ResetSchedule();
        };
    }

    private void ResetSchedule()
    {
        _schedule.Stop();
        _start = null;
        Scheduled.Visibility = _powerOff ? Visibility.Visible : Visibility.Collapsed;
        Scheduled.Content = "Desligar após a fila · Alterar";
    }

    private async void HandleEnd(bool success)
    {
        if (!_powerOff) return;
        _powerOff = false;
        ResetSchedule();
        if (!success || _converting || App.Window.Content.XamlRoot == null) return;
        var dialog = new MotionDialog
        {
            XamlRoot = App.Window.Content.XamlRoot,
            Title = "Fila concluída",
            CloseButtonText = "Cancelar desligamento",
            DefaultButton = ContentDialogButton.Close
        };
        var remaining = 60;
        var countdown = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        var label = new TextBlock { Text = "O computador será desligado em 60 segundos. Salve seu trabalho." };
        label.TextWrapping = TextWrapping.Wrap;
        dialog.Content = label;
        var elapsed = false;
        dialog.Closing += (_, _) => countdown.Stop();
        countdown.Tick += (_, _) =>
        {
            label.Text = $"O computador será desligado em {--remaining} segundos. Salve seu trabalho.";
            if (remaining > 0) return;
            elapsed = true;
            countdown.Stop();
            dialog.Hide();
        };
        try
        {
            App.Window.AppWindow.Show();
            if (App.Window.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter &&
                presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized) presenter.Restore();
            App.Window.Activate();
            countdown.Start();
            await dialog.ShowAsync();
            if (elapsed && !ViewModel.IsDownloadingAll && !_converting && ViewModel.DownloadQueue.Count > 0 &&
                ViewModel.DownloadQueue.All(i => i.IsDownloadComplete))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/s /t 0")
                { UseShellExecute = false, CreateNoWindow = true });
        }
        catch (Exception) { ViewModel.InputError = "Desligamento cancelado. Confira a fila."; }
        finally { countdown.Stop(); }
    }

    internal async Task PasteLinkAsync()
    {
        try { await AddFromDataAsync(Clipboard.GetContent()); }
        catch { ViewModel.InputError = "Não foi possível ler o link da área de transferência."; }
    }

    private async Task AddFromDataAsync(DataPackageView content)
    {
        if (!ViewModel.CanAcceptLinks) return;
        var input = content.Contains(StandardDataFormats.WebLink) ? (await content.GetWebLinkAsync()).AbsoluteUri :
            content.Contains(StandardDataFormats.Text) ? (await content.GetTextAsync()).Trim() : "";
        if (input.Contains('\n')) { ViewModel.AddBatchUrls(input); return; }
        if (!MediaUrlPolicy.TryNormalizeHttpUrl(input, out var url))
        {
            ViewModel.InputError = "Cole um link HTTP ou HTTPS válido.";
            return;
        }
        ViewModel.Url = url;
        if (ViewModel.CanAddUrl) ViewModel.AddUrlCommand.Execute(null);
    }

    private void LinkDragOver(object sender, DragEventArgs e)
    {
        if (!ViewModel.CanAcceptLinks || !(e.DataView.Contains(StandardDataFormats.WebLink) || e.DataView.Contains(StandardDataFormats.Text))) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Adicionar à fila";
        e.Handled = true;
    }

    private async void LinkDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.WebLink) && !e.DataView.Contains(StandardDataFormats.Text)) return;
        e.Handled = true;
        var deferral = e.GetDeferral();
        try { await AddFromDataAsync(e.DataView); }
        catch { ViewModel.InputError = "Não foi possível adicionar o link arrastado."; }
        finally { deferral.Complete(); }
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => ViewModel.Undo();

    private static void Action(MenuFlyout menu, string label, string glyph, Action run, bool enabled = true)
    {
        var item = new MenuFlyoutItem { Text = label, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
        item.Click += (_, _) => run();
        menu.Items.Add(item);
    }

    private void QueueTools(object sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout();
        Action(menu, "Converter arquivo local", "\uE8AB", ConvertFile, !_converting);
        Action(menu, "Programar e desligar", "\uE823", () => Schedule_Click(sender, e));
        Action(menu, "Repetir todos com erro", "\uE72C", async () => await ViewModel.RetryErrorsAsync(), ViewModel.IsNotDownloading);
        Action(menu, "Desfazer remoção    Ctrl+Z", "\uE7A7", ViewModel.Undo, ViewModel.CanUndo);
        menu.Items.Add(new MenuFlyoutSeparator());
        Action(menu, Composer.Visibility == Visibility.Visible ? "Modo compacto" : "Mostrar campo de link", "\uE8A7", ToggleCompact);
        Action(menu, "Novidades da versão", "\uE946", () => WhatsNew(sender, e));
        menu.ShowAt((FrameworkElement)sender);
    }

    private void ToggleCompact()
    {
        Composer.Visibility = Composer.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        ViewModel.Compact = Composer.Visibility == Visibility.Collapsed;
    }

    private void PauseItem(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DownloadItemViewModel item } && item.IsDownloading) item.Hold(true);
    }

    private void CancelItem(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DownloadItemViewModel item }) item.StopItem();
    }

    private async void ItemTools(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DownloadItemViewModel item } button) return;
        if (item.IsHeld) { await ViewModel.RunItemAsync(item); return; }
        var menu = new MenuFlyout();
        if (!item.IsDownloadComplete)
        {
            Action(menu, "Baixar agora", "\uE896", async () => await ViewModel.RunItemAsync(item));
            Action(menu, "Recortar e renomear", "\uE8C6", () => EditItem(item));
            Action(menu, "Pausar este item", "\uE769", () => item.Hold(true));
            Action(menu, "Cancelar este item", "\uE71A", item.StopItem);
            menu.Items.Add(new MenuFlyoutSeparator());
            Action(menu, "Apenas a capa · JPG", "\uEB9F", () => SetSidecar("JPG"));
            Action(menu, "Apenas a legenda · SRT", "\uE7F0", () => SetSidecar("SRT"));
        }
        else Action(menu, "Abrir arquivo", "\uE8A7", () => OpenMedia(item.DownloadedFilePath));
        Action(menu, "Copiar link", "\uE8C8", () =>
        {
            try { var data = new DataPackage(); data.SetText(item.Url); Clipboard.SetContent(data); }
            catch { ViewModel.InputError = "Não foi possível copiar o link."; }
        });
        menu.ShowAt(button);
        void SetSidecar(string format)
        {
            if (!item.CanEditQueue) return;
            item.SetEdit(item.CustomName, 0, null);
            item.OutputFormat = format;
        }
    }

    internal static async void OpenMedia(string path)
    {
        if (!File.Exists(path) || !IsMediaFile(path)) return;
        try { await Launcher.LaunchFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(path)); }
        catch (Exception ex) { AppLogger.LogException(ex, "Open media"); }
    }

    internal static bool IsMediaFile(string path) => HistoryFilterPolicy.GetMediaKind(path) != HistoryMediaKind.Unknown ||
        Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".srt";

    private MotionDialog Form(string title, StackPanel fields, string primary) => new()
    {
        Title = title,
        XamlRoot = XamlRoot,
        PrimaryButtonText = primary,
        CloseButtonText = "Cancelar",
        PrimaryButtonStyle = (Style)Application.Current.Resources["PrimaryAction"],
        Content = new ScrollViewer { MaxHeight = Math.Max(160, XamlRoot.Size.Height - 250), Content = fields }
    };

    private static TextBlock Detail(string text) => new() { Text = text, Style = (Style)Application.Current.Resources["Detail"], MaxWidth = 390 };
    private static StackPanel Fields() => new() { MinWidth = 320, Spacing = 12 };

    private static Func<(double Start, double? End)?> AddTrim(StackPanel fields, double from = 0, double? to = null)
    {
        var start = new TextBox { Header = "Início", Text = MediaTools.Clock(from), Width = 150 };
        var end = new TextBox { Header = "Fim", Text = to is double seconds ? MediaTools.Clock(seconds) : "", PlaceholderText = "Até o fim", Width = 150 };
        fields.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { start, end } });
        fields.Children.Add(Detail("Use segundos, mm:ss ou hh:mm:ss. Deixe o fim vazio para manter o restante."));
        var warning = Detail("");
        warning.Visibility = Visibility.Collapsed;
        fields.Children.Add(warning);
        return () =>
        {
            var a = MediaTools.Seconds(start.Text);
            var b = MediaTools.Seconds(end.Text);
            if (a.HasValue && (string.IsNullOrWhiteSpace(end.Text) || b > a)) return (a.Value, b);
            warning.Text = "Confira o intervalo. O fim deve vir depois do início.";
            warning.Visibility = Visibility.Visible;
            return null;
        };
    }

    private async void EditItem(DownloadItemViewModel item)
    {
        var fields = Fields();
        var name = new TextBox { Header = "Nome sem extensão", PlaceholderText = "Usar o nome padrão", Text = item.CustomName, MaxLength = 140 };
        fields.Children.Add(name);
        var range = AddTrim(fields, item.ClipStart, item.ClipEnd);
        fields.Children.Add(Detail("O recorte é feito localmente após baixar a mídia completa, sem legendas externas."));
        var dialog = Form("Recortar e renomear", fields, "Aplicar");
        dialog.PrimaryButtonClick += (_, e) => e.Cancel = range() == null;
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && item.CanEditQueue && range() is { } interval)
            item.SetEdit(name.Text, interval.Start, interval.End);
    }

    private async void ConvertFile()
    {
        if (_converting) return;
        _converting = true;
        try
        {
            var picker = new FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);
            foreach (var ext in new[] { ".mp4", ".mkv", ".mov", ".webm", ".avi", ".m4v", ".mp3", ".aac", ".m4a", ".opus", ".wav", ".flac", ".ogg" })
                picker.FileTypeFilter.Add(ext);
            var source = await picker.PickSingleFileAsync();
            if (source == null || !IsLoaded) return;
            var fields = Fields();
            fields.Children.Add(Detail(source.Name));
            var audioOnly = HistoryFilterPolicy.GetMediaKind(source.Path) == HistoryMediaKind.Audio;
            var output = new ComboBox { Header = "Converter para", ItemsSource = DownloadPresetPolicy.SupportedFormats.Where(f => !audioOnly && MediaTools.Video(f) || MediaTools.Audio(f)).ToArray(), SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
            fields.Children.Add(output);
            var range = AddTrim(fields);
            fields.Children.Add(Detail("A cópia será salva na pasta de downloads. Arquivos existentes serão mantidos."));
            var dialog = Form("Conversor local", fields, "Converter");
            dialog.PrimaryButtonClick += (_, e) => e.Cancel = range() == null;
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || range() is not { } clip) return;
            var target = Path.Combine(ViewModel.DownloadFolder, MediaTools.SafeName(source.DisplayName) + "." + ((string)output.SelectedItem).ToLowerInvariant());
            using var cancel = new CancellationTokenSource();
            var busy = new MotionDialog { Title = "Convertendo arquivo", XamlRoot = XamlRoot, CloseButtonText = "Cancelar", Content = new ProgressBar { IsIndeterminate = true, Width = 310 } };
            busy.Closing += (_, _) => cancel.Cancel();
            var showing = busy.ShowAsync().AsTask();
            string file;
            try
            {
                file = await MediaTools.ConvertAsync(DownloadService.FfmpegPath, source.Path, target,
                    clip.Start, clip.End, ViewModel.Options.Hardware, cancel.Token, true, ViewModel.Options.Bitrate);
            }
            finally { busy.Hide(); await showing; }
            var done = new MotionDialog { XamlRoot = XamlRoot, Title = "Conversão concluída", Content = file, PrimaryButtonText = "Abrir arquivo", CloseButtonText = "Fechar" };
            if (await done.ShowAsync() == ContentDialogResult.Primary) OpenMedia(file);
        }
        catch (OperationCanceledException) { ViewModel.InputError = "Conversão cancelada."; }
        catch (Exception ex)
        {
            AppLogger.LogException(ex, "Local conversion");
            ViewModel.InputError = "Não foi possível converter. Confira o FFmpeg, o arquivo de origem e a pasta de destino.";
        }
        finally { _converting = false; }
    }

    private async void Schedule_Click(object sender, RoutedEventArgs args)
    {
        var fields = Fields();
        var enable = new CheckBox { Content = "Iniciar a fila no horário abaixo", IsChecked = _start.HasValue, IsEnabled = !ViewModel.IsDownloadingAll };
        var at = _start ?? DateTime.Now.AddMinutes(10);
        var day = new CalendarDatePicker { Date = at, MinDate = DateTimeOffset.Now.Date, HorizontalAlignment = HorizontalAlignment.Stretch };
        var clock = new TimePicker { Time = at.TimeOfDay, ClockIdentifier = "24HourClock", HorizontalAlignment = HorizontalAlignment.Stretch };
        var power = new CheckBox { Content = "Desligar o PC após concluir todos os itens", IsChecked = _powerOff };
        fields.Children.Add(enable);
        fields.Children.Add(day);
        fields.Children.Add(clock);
        fields.Children.Add(power);
        fields.Children.Add(Detail("Válido somente com o GetIt aberto. O desligamento exige a fila inteira concluída sem erros e tem 60 segundos para cancelar."));
        var warning = Detail("");
        fields.Children.Add(warning);
        var dialog = Form("Agendamento", fields, "Salvar");
        dialog.SecondaryButtonText = "Limpar";
        DateTime? planned = null;
        dialog.PrimaryButtonClick += (_, e) =>
        {
            planned = enable.IsChecked == true ? day.Date?.Date.Add(clock.Time) : null;
            if (enable.IsChecked == true && (planned == null || planned <= DateTime.Now || ViewModel.IsDownloadingAll))
            {
                warning.Text = "Escolha um horário futuro com a fila parada.";
                e.Cancel = true;
            }
        };
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.None) return;
        _powerOff = result == ContentDialogResult.Primary && power.IsChecked == true;
        ResetSchedule();
        if (result != ContentDialogResult.Primary || planned == null) return;
        _start = planned;
        Scheduled.Visibility = Visibility.Visible;
        Scheduled.Content = $"Início em {planned:dd/MM HH:mm}" + (_powerOff ? " · Desligar ao concluir" : "") + " · Alterar";
        _schedule.Start();
    }

    private async void WhatsNew(object sender, RoutedEventArgs e)
    {
        var fields = Fields();
        fields.Children.Add(Detail("Adicione links mesmo durante um download. Use Ações para priorizar, pausar, recortar, salvar uma capa ou baixar legendas."));
        fields.Children.Add(Detail("Em Ferramentas, converta arquivos, agende a fila e ative o modo compacto. O Histórico agora tem favoritos, grade e seleção múltipla."));
        fields.Children.Add(Detail("Ative Restaurar fila em Configurações para reaproveitar downloads parciais compatíveis. Use Ctrl+V para adicionar links e Ctrl+Z para desfazer uma remoção."));
        await new MotionDialog { Title = "Novidades do GetIt 0.1.6", XamlRoot = XamlRoot, Content = fields, CloseButtonText = "Entendi" }.ShowAsync();
        NewVersion.Visibility = Visibility.Collapsed;
        try { SettingsService.UpdateSettings(s => s.SeenVersion = AppInfo.CurrentVersion.ToString(3)); }
        catch (JsonFilePersistenceException) { ViewModel.InputError = "Não foi possível salvar as preferências."; }
    }

    private void Thumbnail_Opened(object sender, RoutedEventArgs e) => Motion.Enter((FrameworkElement)sender, 0, 0, 170);
    private void CheckLoaded(object sender, RoutedEventArgs e) => Motion.Track((FrameworkElement)sender);

    private void Progress_Loaded(object sender, RoutedEventArgs e)
    {
        var bar = (ProgressBar)sender;
        if (_progress.ContainsKey(bar)) return;
        var id = bar.RegisterPropertyChangedCallback(FrameworkElement.TagProperty, (_, _) => UpdateBar(bar));
        _progress.Add(bar, (id, null));
        bar.Value = bar.Tag is double p ? p : 0;
    }

    private void Progress_Unloaded(object sender, RoutedEventArgs e)
    {
        var bar = (ProgressBar)sender;
        if (!_progress.Remove(bar, out var state)) return;
        bar.UnregisterPropertyChangedCallback(FrameworkElement.TagProperty, state.Id);
        state.Animation?.Stop();
    }

    private void UpdateBar(ProgressBar bar)
    {
        if (!_progress.TryGetValue(bar, out var state) || bar.Tag is not double value) return;
        var from = bar.Value;
        state.Animation?.Stop();
        bar.Value = value;
        if (!Motion.Enabled || value <= from || bar.Visibility == Visibility.Collapsed) return;
        var step = new DoubleAnimation
        {
            From = from,
            To = value,
            Duration = TimeSpan.FromMilliseconds(155),
            EnableDependentAnimation = true,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        Storyboard.SetTarget(step, bar);
        Storyboard.SetTargetProperty(step, "Value");
        var board = new Storyboard { Children = { step } };
        _progress[bar] = (state.Id, board);
        board.Begin();
    }
}
