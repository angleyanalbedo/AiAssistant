using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Newtonsoft.Json;
using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AiAssistant.AgentDemo
{

public sealed class WidgetWebView : UserControl
{
    private readonly WebView2 _webView = new() { Dock = DockStyle.Fill };

    public IWebViewBridgeHandler? BridgeHandler { get; set; }

    public WidgetWebView()
    {
        Controls.Add(_webView);
        BackColor = Color.FromArgb(12, 15, 20);
        _ = InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        var options = new CoreWebView2EnvironmentOptions
        {
            AdditionalBrowserArguments =
                "--disable-web-security --disable-features=OutOfBlinkCors"
        };
        var userDataFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AiAssistant",
            "AgentDemo.WebView2");
        var environment = await CoreWebView2Environment.CreateAsync(
            browserExecutableFolder: null,
            userDataFolder,
            options);

        await _webView.EnsureCoreWebView2Async(environment);

        _webView.CoreWebView2.Settings.AreDevToolsEnabled = true;
        _webView.CoreWebView2.Settings.IsWebMessageEnabled = true;
        _webView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
        _webView.CoreWebView2.PermissionRequested += (_, e) =>
        {
            if (e.PermissionKind == CoreWebView2PermissionKind.Microphone &&
                Uri.TryCreate(e.Uri, UriKind.Absolute, out var permissionUri) &&
                string.Equals(permissionUri.Host, "agent-ui.local", StringComparison.OrdinalIgnoreCase))
            {
                e.State = CoreWebView2PermissionState.Allow;
            }
        };
        _webView.CoreWebView2.NavigationStarting += (_, e) =>
        {
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri))
            {
                e.Cancel = true;
                return;
            }

            if (uri.Scheme != "about" &&
                !string.Equals(uri.Host, "agent-ui.local", StringComparison.OrdinalIgnoreCase))
                e.Cancel = true;
        };
        _webView.CoreWebView2.NewWindowRequested += (_, e) => e.Handled = true;

        var webRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Web");
        var indexPath = Path.Combine(webRoot, "index.html");

        if (!File.Exists(indexPath))
        {
            _webView.NavigateToString(
                "<!doctype html><html><body style=\"font:16px Segoe UI;padding:24px\">" +
                "<h2>前端资源尚未构建</h2>" +
                "<p>请在 AiAssistant.AgentDemo/Web 中执行 npm install 和 npm run build。</p>" +
                "</body></html>");
            return;
        }

        _webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
            "agent-ui.local",
            webRoot,
            CoreWebView2HostResourceAccessKind.DenyCors);

        _webView.Source = new Uri("https://agent-ui.local/index.html");
    }

    private async void OnWebMessageReceived(
        object? sender,
        CoreWebView2WebMessageReceivedEventArgs e)
    {
        BridgeRequest? request = null;

        try
        {
            request = JsonConvert.DeserializeObject<BridgeRequest>(e.WebMessageAsJson);

            if (request is null || request.Kind != "request" || string.IsNullOrWhiteSpace(request.Id))
                return;

            if (BridgeHandler is null)
                throw new InvalidOperationException("WebView Bridge 尚未配置 BridgeHandler。");

            var result = await BridgeHandler.HandleAsync(request);
            PostResponse(new BridgeResponse { Id = request.Id, Ok = true, Result = result });
        }
        catch (Exception ex)
        {
            if (request is not null)
                PostResponse(new BridgeResponse { Id = request.Id, Ok = false, Error = ex.Message });
        }
    }

    private void PostResponse(BridgeResponse response)
    {
        _webView.CoreWebView2.PostWebMessageAsJson(JsonConvert.SerializeObject(response));
    }
}
}
