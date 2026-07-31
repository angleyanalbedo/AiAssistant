using System.Text.Json;

namespace AiAssistant.AgentDemo;

public sealed class Main : Form, IWebViewBridgeHandler
{
    private readonly RichTextBox _editor;
    private readonly WidgetWebView _agentWidget;
    private readonly AgentConfig _config;
    private readonly Label _status;

    public Main()
    {
        Text = "AiAssistant Agent + WinForms Bridge";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(860, 620);
        Size = new Size(1120, 760);
        BackColor = Color.FromArgb(22, 25, 30);

        _config = AgentConfig.Load();
        _editor = CreateEditor();
        _agentWidget = new WidgetWebView { Dock = DockStyle.Fill };
        _agentWidget.BridgeHandler = this;
        _status = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 26,
            Padding = new Padding(10, 4, 0, 0),
            ForeColor = Color.FromArgb(150, 160, 175),
            BackColor = Color.FromArgb(17, 20, 25),
            Text = "就绪 · 选中左侧代码后，可让 Agent 读取、替换或在光标处插入"
        };

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            SplitterWidth = 5,
            FixedPanel = FixedPanel.Panel2,
            BackColor = Color.FromArgb(45, 50, 60)
        };

        split.Panel1.Controls.Add(_editor);
        split.Panel1.Controls.Add(CreateEditorHeader());
        split.Panel2.Controls.Add(_agentWidget);

        Controls.Add(split);
        Controls.Add(_status);

        Shown += (_, _) => ConfigureSplitContainer(split);
    }

    private static void ConfigureSplitContainer(SplitContainer split)
    {
        const int editorMinWidth = 420;
        const int chatMinWidth = 340;
        const int preferredChatWidth = 420;

        // SplitContainer 在构造阶段仍是默认小尺寸，必须等窗体完成布局后设置。
        split.Panel1MinSize = editorMinWidth;
        split.Panel2MinSize = chatMinWidth;

        var minimumDistance = split.Panel1MinSize;
        var maximumDistance = split.Width - split.Panel2MinSize;
        var preferredDistance = split.Width - preferredChatWidth - split.SplitterWidth;

        split.SplitterDistance = Math.Clamp(
            preferredDistance,
            minimumDistance,
            maximumDistance);
    }

    private static RichTextBox CreateEditor()
    {
        return new RichTextBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackColor = Color.FromArgb(14, 17, 22),
            ForeColor = Color.FromArgb(216, 222, 233),
            SelectionColor = Color.FromArgb(216, 222, 233),
            Font = new Font("Cascadia Code", 11F),
            AcceptsTab = true,
            WordWrap = false,
            Text = """
                   using System;

                   public static class PriceCalculator
                   {
                       public static decimal Calculate(decimal price, int count)
                       {
                           // 选中这个方法，然后让右侧 Agent 重构或解释
                           return price * count;
                       }
                   }
                   """
        };
    }

    private static Control CreateEditorHeader()
    {
        var header = new Panel
        {
            Dock = DockStyle.Top,
            Height = 42,
            BackColor = Color.FromArgb(25, 29, 36)
        };
        header.Controls.Add(new Label
        {
            AutoSize = true,
            Location = new Point(14, 13),
            ForeColor = Color.FromArgb(205, 211, 222),
            Text = "Program.cs  ·  测试编辑器"
        });
        return header;
    }

    public Task<object?> HandleAsync(BridgeRequest request)
    {
        if (InvokeRequired)
        {
            var completion = new TaskCompletionSource<object?>();
            BeginInvoke(async () =>
            {
                try { completion.SetResult(await HandleAsync(request)); }
                catch (Exception ex) { completion.SetException(ex); }
            });
            return completion.Task;
        }

        object? result = request.Method switch
        {
            "get_config" => new
            {
                apiKey = _config.ApiKey,
                baseUrl = _config.BaseUrl,
                model = _config.Model
            },
            "get_editor_context" => new
            {
                language = "csharp",
                fileName = "Program.cs",
                cursor = _editor.SelectionStart,
                selectionLength = _editor.SelectionLength
            },
            "read_selection" => new
            {
                text = _editor.SelectedText,
                start = _editor.SelectionStart,
                length = _editor.SelectionLength
            },
            "read_document" => new { text = _editor.Text, fileName = "Program.cs" },
            "insert_at_cursor" => InsertAtCursor(GetString(request.Params, "code")),
            "replace_selection" => ReplaceSelection(GetString(request.Params, "code")),
            "focus_editor" => FocusEditor(),
            _ => throw new InvalidOperationException($"未知 Bridge 方法：{request.Method}")
        };

        return Task.FromResult<object?>(result);
    }

    private object InsertAtCursor(string code)
    {
        var position = _editor.SelectionStart;
        _editor.SelectedText = code;
        _editor.SelectionStart = position + code.Length;
        _editor.SelectionLength = 0;
        _editor.Focus();
        SetStatus($"已在位置 {position} 插入 {code.Length} 个字符");
        return new { inserted = true, position, length = code.Length };
    }

    private object ReplaceSelection(string code)
    {
        var position = _editor.SelectionStart;
        var replacedLength = _editor.SelectionLength;
        _editor.SelectedText = code;
        _editor.SelectionStart = position + code.Length;
        _editor.SelectionLength = 0;
        _editor.Focus();
        SetStatus($"已替换 {replacedLength} 个字符，新内容 {code.Length} 个字符");
        return new { replaced = true, position, oldLength = replacedLength, newLength = code.Length };
    }

    private object FocusEditor()
    {
        _editor.Focus();
        return new { focused = true };
    }

    private void SetStatus(string text) => _status.Text = $"{DateTime.Now:HH:mm:ss} · {text}";

    private static string GetString(JsonElement element, string property)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(property, out var value))
            return value.GetString() ?? "";

        throw new ArgumentException($"缺少参数：{property}");
    }
}
