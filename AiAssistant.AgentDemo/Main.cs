using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;
using WeifenLuo.WinFormsUI.Docking;

namespace AiAssistant.AgentDemo
{
    public sealed class Main : Form, IToolAdapter
    {
        private readonly DockPanel _dockPanel;
        private readonly RichTextBox _editor;
        private readonly Label _status;
        private readonly AgentConfig _config;
        private readonly string _configPath;
        private string _currentFilePath = "Program.cs";

        public Main()
        {
            Text = "AiAssistant Agent Demo";
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(1000, 650);
            Size = new Size(1280, 800);

            _configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
            EnsureConfigFile();
            _config = AgentConfig.Load(_configPath);

            _status = new Label
            {
                Dock = DockStyle.Bottom,
                Height = 24,
                Padding = new Padding(8, 4, 0, 0),
                Text = "就绪"
            };

            _dockPanel = new DockPanel
            {
                Dock = DockStyle.Fill,
                DocumentStyle = DocumentStyle.DockingWindow,
                BackColor = Color.FromArgb(30, 30, 30)
            };
            _dockPanel.Theme = new VS2015DarkTheme();

            _editor = CreateEditor();
            var editorDocument = new EditorDockContent(_editor) { Text = "Program.cs" };
            editorDocument.Show(_dockPanel, DockState.Document);

            var handler = new AgentBridgeHandler(
                _config,
                AppDomain.CurrentDomain.BaseDirectory,
                RunOnUiThreadAsync,
                this);

            var chat = new ChatDockContent(handler);
            chat.Show(_dockPanel, DockState.DockRight);

            Controls.Add(_dockPanel);
            Controls.Add(_status);
        }

        private void EnsureConfigFile()
        {
            if (File.Exists(_configPath)) return;

            File.WriteAllText(_configPath,
                "{\r\n" +
                "  \"Provider\": \"openai-compatible\",\r\n" +
                "  \"ApiKey\": \"\",\r\n" +
                "  \"BaseUrl\": \"https://api.deepseek.com\",\r\n" +
                "  \"Model\": \"deepseek-v4-flash\"\r\n" +
                "}");
        }

        private static RichTextBox CreateEditor()
        {
            return new RichTextBox
            {
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.None,
                BackColor = Color.FromArgb(14, 17, 22),
                ForeColor = Color.FromArgb(216, 222, 233),
                Font = new Font("Consolas", 11F),
                AcceptsTab = true,
                WordWrap = false,
                Text =
                    "using System;\r\n\r\n" +
                    "public static class PriceCalculator\r\n" +
                    "{\r\n" +
                    "    public static decimal Calculate(decimal price, int count)\r\n" +
                    "    {\r\n" +
                    "        return price * count;\r\n" +
                    "    }\r\n" +
                    "}"
            };
        }

        private Task<object> RunOnUiThreadAsync(Func<Task<object>> operation)
        {
            var completion = new TaskCompletionSource<object>();
            if (InvokeRequired)
            {
                BeginInvoke(new Action(async delegate
                {
                    try { completion.SetResult(await operation()); }
                    catch (Exception ex) { completion.SetException(ex); }
                }));
                return completion.Task;
            }

            return operation();
        }

        public void RegisterTools(AgentToolRegistry registry)
        {
            if (registry == null) throw new ArgumentNullException("registry");

            registry.Register("get_editor_context", "获取当前编辑器上下文", EmptySchema(), "read", p => Task.FromResult(GetEditorContext()), true);
            registry.Register("read_selection", "读取当前编辑器选区", EmptySchema(), "read", p => Task.FromResult(ReadSelection()), true);
            registry.Register("read_document", "读取当前文档", EmptySchema(), "read", p => Task.FromResult(ReadDocument()), true);
            registry.Register("insert_at_cursor", "在当前光标处插入代码", CodeSchema(), "write", p => Task.FromResult(InsertAtCursor(GetString(p, "code"))), true);
            registry.Register("replace_selection", "替换当前选区", CodeSchema(), "write", p => Task.FromResult(ReplaceSelection(GetString(p, "code"))), true);
            registry.Register("edit", "按文档位置直接编辑", EditSchema(), "write", p => Task.FromResult(Edit(GetString(p, "code"), GetInt(p, "start"), GetInt(p, "length"), GetOptionalString(p, "section"))), true);
            registry.Register("focus_editor", "聚焦当前编辑器", EmptySchema(), "safe", p => Task.FromResult(FocusEditor()), true);
            registry.Register("get_diagnostics", "获取编辑器诊断信息", EmptySchema(), "read", p => Task.FromResult(GetDiagnostics()), true);
            registry.Register("open_file", "打开文件", PathSchema(), "write", p => Task.FromResult(OpenFile(GetString(p, "path"))), true);
            registry.Register("save_document", "保存当前文档", EmptySchema(), "write", p => Task.FromResult(SaveDocument()), true);
        }

        private static JObject EmptySchema() => Schema();
        private static JObject CodeSchema() => Schema(new JProperty("code", StringProperty()), "code");
        private static JObject PathSchema() => Schema(new JProperty("path", StringProperty()), "path");
        private static JObject EditSchema() => Schema(
            new JProperty("code", StringProperty()),
            new JProperty("start", IntegerProperty()),
            new JProperty("length", IntegerProperty()),
            new JProperty("section", StringProperty()),
            "code", "start", "length");
        private static JObject StringProperty() => new JObject { ["type"] = "string" };
        private static JObject IntegerProperty() => new JObject { ["type"] = "integer" };
        private static JObject Schema(params object[] items)
        {
            var properties = new JObject();
            var required = new JArray();
            foreach (var item in items)
            {
                var property = item as JProperty;
                if (property != null) properties.Add(property);
                else required.Add((string)item);
            }
            var schema = new JObject { ["type"] = "object", ["properties"] = properties, ["additionalProperties"] = false };
            if (required.Count > 0) schema["required"] = required;
            return schema;
        }
        private static string GetString(JObject value, string name) =>
            value[name]?.Value<string>() ?? throw new ArgumentException("缺少参数：" + name);
        private static string GetOptionalString(JObject value, string name) => value[name]?.Value<string>();
        private static int GetInt(JObject value, string name) =>
            value[name]?.Value<int?>() ?? throw new ArgumentException("缺少参数：" + name);

        public object GetEditorContext()
        {
            return new
            {
                language = "csharp",
                fileName = Path.GetFileName(_currentFilePath),
                cursor = _editor.SelectionStart,
                selectionLength = _editor.SelectionLength
            };
        }

        public object ReadSelection()
        {
            return new { text = _editor.SelectedText, start = _editor.SelectionStart, length = _editor.SelectionLength };
        }

        public object ReadDocument()
        {
            return new { text = _editor.Text, fileName = Path.GetFileName(_currentFilePath) };
        }

        public object InsertAtCursor(string code)
        {
            var position = _editor.SelectionStart;
            _editor.SelectedText = code;
            _editor.SelectionStart = position + code.Length;
            _editor.SelectionLength = 0;
            _editor.Focus();
            SetStatus("已在光标处插入代码");
            return new { inserted = true, position, length = code.Length };
        }

        public object ReplaceSelection(string code)
        {
            var position = _editor.SelectionStart;
            var oldLength = _editor.SelectionLength;
            _editor.SelectedText = code;
            _editor.SelectionStart = position + code.Length;
            _editor.SelectionLength = 0;
            _editor.Focus();
            SetStatus("已替换当前选区");
            return new { replaced = true, position, oldLength = oldLength, newLength = code.Length };
        }

        public object Edit(string code, int start, int length, string section)
        {
            if (code == null) throw new ArgumentNullException("code");
            if (start < 0 || length < 0 || start > _editor.TextLength - length)
                throw new ArgumentOutOfRangeException("start");

            _editor.Select(start, length);
            _editor.SelectedText = code;
            _editor.SelectionStart = start + code.Length;
            _editor.SelectionLength = 0;
            _editor.Focus();
            SetStatus("已按文档范围编辑");
            return new { edited = true, start, oldLength = length, newLength = code.Length, section };
        }

        public object FocusEditor()
        {
            _editor.Focus();
            return new { focused = true };
        }

        public object GetDiagnostics()
        {
            return new { diagnostics = new object[0], source = "demo-editor" };
        }

        public object OpenFile(string path)
        {
            _currentFilePath = path;
            _editor.Text = File.ReadAllText(path);
            _editor.SelectionStart = 0;
            _editor.SelectionLength = 0;
            SetStatus("已打开 " + path);
            return new { opened = true, path = path, length = _editor.TextLength };
        }

        public object SaveDocument()
        {
            File.WriteAllText(_currentFilePath, _editor.Text);
            _editor.Modified = false;
            SetStatus("已保存 " + _currentFilePath);
            return new { saved = true, path = _currentFilePath };
        }

        private void SetStatus(string text)
        {
            _status.Text = DateTime.Now.ToString("HH:mm:ss") + " · " + text;
        }
    }

    internal sealed class EditorDockContent : DockContent
    {
        public EditorDockContent(Control editor)
        {
            Controls.Add(editor);
            ShowHint = DockState.Document;
        }
    }

    internal sealed class ChatDockContent : DockContent
    {
        public ChatDockContent(AgentBridgeHandler handler)
        {
            Text = "AI 助手";
            ShowHint = DockState.DockRight;
            DockAreas = DockAreas.DockRight | DockAreas.Float;
            MinimumSize = new Size(360, 400);
            var widget = new WidgetWebView { Dock = DockStyle.Fill, BridgeHandler = handler };
            Controls.Add(widget);
        }
    }
}
