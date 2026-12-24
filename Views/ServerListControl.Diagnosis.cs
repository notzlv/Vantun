using System;
using System.Threading;
using System.Threading.Tasks;
using XrayUI.Helpers;
using XrayUI.Models;

namespace XrayUI.Views;

public sealed partial class ServerListControl
{
    private async Task ShowDiagnosisAsync(ServerEntry server)
    {
        using var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        var body = new StackPanel { Spacing = 10, Width = 390 };
        void Note(string text) => body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        var duplicates = ViewModel.CountIdentical(server);
        if (duplicates > 1) Note(Loc.Format("Diag_Duplicates", duplicates));
        Note(Loc.GetString("Diag_Help"));
        var hint = new Button { Content = Loc.GetString("Diag_Hint") };
        if (!string.IsNullOrEmpty(server.SubscriptionId)) body.Children.Add(hint);
        var target = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        body.Children.Add(target);
        var run = new Button { Content = Loc.GetString("Diag_Run") };
        body.Children.Add(run);
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        body.Children.Add(text);
        string? url = null;
        hint.Click += async (_, _) =>
        {
            hint.IsEnabled = run.IsEnabled = false;
            target.Text = L.ServerDetail_Testing;
            try
            {
                url = await ViewModel.ReadCheckHintAsync(server);
                if (!token.IsCancellationRequested)
                    target.Text = url == null ? Loc.GetString("Diag_NoHint") : "HEAD   " + url;
            }
            catch { target.Text = L.ServerDetail_Failed; }
            finally { run.IsEnabled = true; }
        };
        run.Click += async (_, _) =>
        {
            run.IsEnabled = hint.IsEnabled = false;
            text.Text = L.ServerDetail_Testing;
            try { text.Text = await ViewModel.DiagnoseAsync(server, url, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch { text.Text = L.ServerDetail_Failed; }
            finally { run.IsEnabled = true; hint.IsEnabled = url == null; }
        };
        var dialog = new ContentDialog
        {
            Title = Loc.GetString("Diag_Title"), XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
            CloseButtonText = Loc.GetString("Settings_Close"),
            Content = new ScrollViewer { Content = body, MaxHeight = 390 }
        };
        try { await dialog.ShowAsync(); }
        catch (System.Runtime.InteropServices.COMException) { }
        finally { lifetime.Cancel(); }
    }
}
