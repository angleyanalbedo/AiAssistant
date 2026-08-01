using System.Text.Json;

namespace AiAssistant.AgentDemo;

public sealed class Main : Form, IEditorHostAdapter
{
    private readonly RichTextBox _editor;
    private readonly WidgetWebView _agentWidget;
    private readonly AgentConfig _config;
    private readonly Label _status;
    private readonly AgentBridgeHandler _bridgeHandler;
    private string _currentFilePath = "Program.cs";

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
        _bridgeHandler = new AgentBridgeHandler(
            _config,
            this,
            Environment.CurrentDirectory,
            RunOnUiThreadAsync);
        _agentWidget.BridgeHandler = _bridgeHandler;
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

    private Task<object?> RunOnUiThreadAsync(Func<Task<object?>> operation)
    {
        if (InvokeRequired)
        {
            var completion = new TaskCompletionSource<object?>();
            BeginInvoke(async () =>
            {
                try { completion.SetResult(await operation()); }
                catch (Exception ex) { completion.SetException(ex); }
            });
            return completion.Task;
        }

        return operation();
    }

    public object GetEditorContext() => new
    {
        language = "csharp",
        fileName = Path.GetFileName(_currentFilePath),
        cursor = _editor.SelectionStart,
        selectionLength = _editor.SelectionLength
    };

    public object ReadSelection() => new
    {
        text = _editor.SelectedText,
        start = _editor.SelectionStart,
        length = _editor.SelectionLength
    };

    public object ReadDocument() => new { text = _editor.Text, fileName = Path.GetFileName(_currentFilePath) };

    public object InsertAtCursor(string code)
    {
        var position = _editor.SelectionStart;
        _editor.SelectedText = code;
        _editor.SelectionStart = position + code.Length;
        _editor.SelectionLength = 0;
        _editor.Focus();
        SetStatus($"已在位置 {position} 插入 {code.Length} 个字符");
        return new { inserted = true, position, length = code.Length };
    }

    public object ReplaceSelection(string code)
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

    public object FocusEditor()
    {
        _editor.Focus();
        return new { focused = true };
    }

    public object GetDiagnostics() => new { diagnostics = Array.Empty<object>(), source = "demo-editor" };

    public object OpenFile(string path)
    {
        _currentFilePath = path;
        _editor.Text = File.ReadAllText(path);
        _editor.SelectionStart = 0;
        _editor.SelectionLength = 0;
        SetStatus($"已打开 {path}");
        return new { opened = true, path, length = _editor.TextLength };
    }

    public object SaveDocument()
    {
        File.WriteAllText(_currentFilePath, _editor.Text);
        _editor.Modified = false;
        SetStatus($"已保存 {_currentFilePath}");
        return new { saved = true, path = _currentFilePath };
    }

    private void SetStatus(string text) => _status.Text = $"{DateTime.Now:HH:mm:ss} · {text}";

}
