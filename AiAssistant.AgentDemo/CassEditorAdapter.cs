using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace AiAssistant.AgentDemo
{

/// <summary>
/// Registers CASS/StoneEditor TextView operations without making the bridge
/// depend on the StoneEditor assembly.
///
/// The active editor provider is important because CASS can have multiple
/// document tabs. Every bridge request is routed to the editor that is active
/// at the time the request is handled.
/// </summary>
public sealed class CassEditorAdapter : IToolAdapter
{
    private const BindingFlags InstanceMembers =
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private readonly Func<Control> _getActiveEditor;
    private readonly Func<Control> _getActiveVariableEditor;
    private readonly Func<string> _getCurrentFilePath;
    private readonly Func<object> _getDiagnostics;
    private readonly Func<string, object> _openFile;
    private readonly Func<object> _saveDocument;

    public CassEditorAdapter(
        Func<Control> getActiveEditor,
        Func<string> getCurrentFilePath = null,
        Func<object> getDiagnostics = null,
        Func<string, object> openFile = null,
        Func<object> saveDocument = null)
        : this(getActiveEditor, null, getCurrentFilePath, getDiagnostics, openFile, saveDocument)
    {
    }

    public CassEditorAdapter(
        Func<Control> getActiveEditor,
        Func<Control> getActiveVariableEditor,
        Func<string> getCurrentFilePath,
        Func<object> getDiagnostics = null,
        Func<string, object> openFile = null,
        Func<object> saveDocument = null)
    {
        if (getActiveEditor == null)
            throw new ArgumentNullException("getActiveEditor");

        _getActiveEditor = getActiveEditor;
        _getActiveVariableEditor = getActiveVariableEditor;
        _getCurrentFilePath = getCurrentFilePath;
        _getDiagnostics = getDiagnostics;
        _openFile = openFile;
        _saveDocument = saveDocument;
    }

    public void RegisterTools(AgentToolRegistry registry)
    {
        if (registry == null) throw new ArgumentNullException("registry");
        registry.Register("get_editor_context", "获取当前编辑器上下文", EmptySchema(), "read", p => Task.FromResult(GetEditorContext()), true);
        registry.Register("read_selection", "读取当前编辑器选区", EmptySchema(), "read", p => Task.FromResult(ReadSelection()), true);
        registry.Register("read_document", "读取变量区和代码区", EmptySchema(), "read", p => Task.FromResult(ReadDocument()), true);
        registry.Register("get_diagnostics", "获取编辑器诊断信息", EmptySchema(), "read", p => Task.FromResult(GetDiagnostics()), true);
        registry.Register("insert_at_cursor", "在当前光标处插入代码", Schema(new JProperty("code", StringProperty()), new JProperty("section", SectionProperty()), "code"), "write", p => Task.FromResult(InsertForTool(p)), true);
        registry.Register("replace_selection", "替换当前选区", Schema(new JProperty("code", StringProperty()), new JProperty("section", SectionProperty()), "code"), "write", p => Task.FromResult(ReplaceForTool(p)), true);
        registry.Register("edit", "按文档位置直接编辑", Schema(new JProperty("code", StringProperty()), new JProperty("start", IntegerProperty()), new JProperty("length", IntegerProperty()), new JProperty("section", SectionProperty()), "code", "start", "length", "section"), "write", p => Task.FromResult(Edit(GetString(p, "code"), p.Value<int>("start"), p.Value<int>("length"), GetString(p, "section"))), true);
        registry.Register("focus_editor", "聚焦当前编辑器", EmptySchema(), "safe", p => Task.FromResult(FocusEditor()), true);
        registry.Register("open_file", "打开文件", Schema(new JProperty("path", StringProperty()), "path"), "write", p => Task.FromResult(OpenFile(GetString(p, "path"))), true);
        registry.Register("save_document", "保存当前文档", EmptySchema(), "write", p => Task.FromResult(SaveDocument()), true);
    }

    private object InsertForTool(JObject parameters)
    {
        var code = GetString(parameters, "code");
        var section = GetOptionalString(parameters, "section");
        return string.IsNullOrWhiteSpace(section) ? InsertAtCursor(code) : InsertAtCursor(code, section);
    }

    private object ReplaceForTool(JObject parameters)
    {
        var code = GetString(parameters, "code");
        var section = GetOptionalString(parameters, "section");
        return string.IsNullOrWhiteSpace(section) ? ReplaceSelection(code) : ReplaceSelection(code, section);
    }

    public object GetEditorContext()
    {
        var section = GetActiveSection();
        var editor = ResolveEditor(section);
        var selection = GetSelectionRange(editor);
        var filePath = GetFilePath();

        return new
        {
            language = GetLanguage(editor, filePath),
            fileName = string.IsNullOrWhiteSpace(filePath)
                ? string.Empty
                : Path.GetFileName(filePath),
            cursor = GetCaretOffset(editor),
            selectionLength = selection.Length,
            activeSection = section,
            sections = new[]
            {
                new { id = "variables", available = HasEditor("variables") },
                new { id = "code", available = HasEditor("code") }
            }
        };
    }

    public object ReadSelection()
    {
        var editor = ResolveEditor(GetActiveSection());
        var section = GetActiveSection();
        var selection = GetSelectionRange(editor);
        var text = selection.Length == 0
            ? string.Empty
            : GetDocumentText(editor, selection.Start, selection.Length);

        return new
        {
            text,
            start = selection.Start,
            length = selection.Length,
            section
        };
    }

    public object ReadDocument()
    {
        var editor = _getActiveEditor != null ? _getActiveEditor() : null;
        var variableEditor = _getActiveVariableEditor != null
            ? _getActiveVariableEditor()
            : null;
        var filePath = GetFilePath();

        return new
        {
            text = editor == null ? string.Empty : GetDocumentText(editor),
            fileName = string.IsNullOrWhiteSpace(filePath)
                ? string.Empty
                : Path.GetFileName(filePath),
            sections = new[]
            {
                new
                {
                    id = "variables",
                    title = "变量声明区",
                    available = variableEditor != null,
                    text = variableEditor == null ? string.Empty : GetDocumentText(variableEditor)
                },
                new
                {
                    id = "code",
                    title = "ST/IL 代码区",
                    available = editor != null,
                    text = editor == null ? string.Empty : GetDocumentText(editor)
                }
            }
        };
    }

    public object ReadSection(string section)
    {
        var editor = ResolveEditor(section);
        return new
        {
            id = NormalizeSection(section),
            text = GetDocumentText(editor),
            fileName = Path.GetFileName(GetFilePath())
        };
    }

    public object InsertAtCursor(string code)
    {
        return InsertAtCursorCore(code, GetEditor());
    }

    private object InsertAtCursorCore(string code, Control editor)
    {
        if (code == null)
            throw new ArgumentNullException("code");

        var textToInsert = NormalizeLineEndings(code);
        var position = GetCaretOffset(editor);
        var oldLength = GetDocumentLength(editor);

        // Preferred integration point: a public method added to CASS TextView.
        // This keeps undo/redo, selection and repaint behavior inside CASS.
        object ignored;
        if (!TryInvoke(editor, "InsertTextAtCursor", new object[] { textToInsert }, out ignored))
        {
            // InputChar validates the current column with s.Length. That is
            // correct for normal typing but rejects a multi-line code block
            // because the complete block length is treated as one line.
            // CASS already uses ReplaceSelectionWithText for Enter/new lines,
            // so use that established document path for multi-line insertion.
            if (ContainsNewLine(textToInsert))
            {
                InvokeRequiredMethod(
                    editor,
                    "ReplaceSelectionWithText",
                    new object[] { textToInsert });
            }
            else
            {
                // Compatibility path for ordinary single-line input:
                // keyboardEventHandlers.InputChar(caret.Offset, text).
                var keyboard = GetRequiredMember(editor, "keyboardEventHandlers");
                InvokeRequiredMethod(
                    keyboard,
                    "InputChar",
                    new object[] { position, textToInsert });
            }
        }

        var newLength = GetDocumentLength(editor);
        var currentOffset = GetCaretOffset(editor);

        // Some older InputChar implementations insert the text but do not move
        // the caret when the input contains more than one character.
        if (newLength - oldLength == textToInsert.Length && currentOffset == position)
            SetCaretOffset(editor, position + textToInsert.Length);

        RefreshEditor(editor);
        editor.Focus();

        return new
        {
            inserted = true,
            position,
            length = textToInsert.Length,
            cursor = GetCaretOffset(editor)
        };
    }

    public object InsertAtCursor(string code, string section)
    {
        return InsertAtCursorCore(code, ResolveEditor(section));
    }

    public object ReplaceSelection(string code)
    {
        return ReplaceSelectionCore(code, GetEditor());
    }

    private object ReplaceSelectionCore(string code, Control editor)
    {
        if (code == null)
            throw new ArgumentNullException("code");

        var replacement = NormalizeLineEndings(code);
        var selection = GetSelectionRange(editor);

        if (selection.Length == 0)
            return InsertAtCursorCore(replacement, editor);

        // Replacing a selection must remain a CASS operation so that its
        // document events and undo stack stay correct. We deliberately do not
        // mutate DocumentText through reflection here.
        object ignored;
        if (!TryInvoke(editor, "ReplaceSelectedText", new object[] { replacement }, out ignored) &&
            !TryInvoke(editor, "ReplaceSelectionWithText", new object[] { replacement }, out ignored))
        {
            throw new NotSupportedException(
                "CASS TextView 未提供 ReplaceSelectedText(string) 或 " +
                "ReplaceSelectionWithText(string)。" +
                "未选中文本时 insert_at_cursor 已可正常使用。");
        }

        RefreshEditor(editor);
        editor.Focus();

        return new
        {
            replaced = true,
            position = selection.Start,
            oldLength = selection.Length,
            newLength = replacement.Length,
            cursor = GetCaretOffset(editor)
        };
    }

    public object ReplaceSelection(string code, string section)
    {
        return ReplaceSelectionCore(code, ResolveEditor(section));
    }

    /// <summary>
    /// Replaces an arbitrary document range without depending on the current
    /// UI selection. This is the direct edit operation used by the agent.
    /// </summary>
    public object Edit(string code, int start, int length, string section)
    {
        if (code == null)
            throw new ArgumentNullException("code");
        if (start < 0 || length < 0)
            throw new ArgumentOutOfRangeException("start");

        var editor = ResolveEditor(section);
        var document = GetRequiredMember(editor, "Document");
        var documentLength = GetDocumentLength(editor);
        if (start > documentLength || length > documentLength - start)
            throw new ArgumentOutOfRangeException("length", "编辑范围超出文档长度。");

        var replacement = NormalizeLineEndings(code);
        InvokeRequiredMethod(document, "Replace", new object[] { start, length, replacement });

        SetCaretOffset(editor, start + replacement.Length);
        RefreshEditor(editor);
        editor.Focus();

        return new
        {
            edited = true,
            section = NormalizeSection(section),
            start,
            oldLength = length,
            newLength = replacement.Length,
            cursor = GetCaretOffset(editor)
        };
    }

    public object FocusEditor()
    {
        var editor = GetEditor();
        var focused = editor.Focus();
        RefreshEditor(editor);
        return new { focused = focused || editor.Focused };
    }

    public object GetDiagnostics()
    {
        return _getDiagnostics != null
            ? _getDiagnostics()
            : new { diagnostics = new object[0], source = "cass-editor" };
    }

    public object OpenFile(string path)
    {
        if (_openFile == null)
            throw new NotSupportedException("宿主尚未向 CassEditorAdapter 提供打开文件委托。");

        return _openFile(path);
    }

    public object SaveDocument()
    {
        if (_saveDocument == null)
            throw new NotSupportedException("宿主尚未向 CassEditorAdapter 提供保存文档委托。");

        return _saveDocument();
    }

    private Control GetEditor()
    {
        var editor = _getActiveEditor();
        if (editor == null || editor.IsDisposed)
            throw new InvalidOperationException("当前没有可用的 CASS 文本编辑器。");

        return editor;
    }

    private string GetActiveSection()
    {
        var variableEditor = _getActiveVariableEditor == null ? null : _getActiveVariableEditor();
        if (variableEditor != null && !variableEditor.IsDisposed && variableEditor.ContainsFocus)
            return "variables";

        var codeEditor = _getActiveEditor == null ? null : _getActiveEditor();
        if (codeEditor != null && !codeEditor.IsDisposed && codeEditor.ContainsFocus)
            return "code";

        if (codeEditor != null && !codeEditor.IsDisposed)
            return "code";

        if (variableEditor != null && !variableEditor.IsDisposed)
            return "variables";

        throw new InvalidOperationException("当前没有可用的变量或代码编辑器。");
    }

    private bool HasEditor(string section)
    {
        if (section == "variables")
            return _getActiveVariableEditor != null && _getActiveVariableEditor() != null;

        return _getActiveEditor != null && _getActiveEditor() != null;
    }

    private Control ResolveEditor(string section)
    {
        var normalized = NormalizeSection(section);
        Control editor = null;

        if (normalized == "variables")
            editor = _getActiveVariableEditor == null ? null : _getActiveVariableEditor();
        else if (normalized == "code")
            editor = _getActiveEditor == null ? null : _getActiveEditor();
        else
            throw new ArgumentException("section 必须是 variables 或 code。", "section");

        if (editor == null || editor.IsDisposed)
            throw new InvalidOperationException(
                normalized == "variables"
                    ? "当前没有可用的变量声明编辑器。"
                    : "当前没有可用的代码编辑器。");

        return editor;
    }

    private static string NormalizeSection(string section)
    {
        return string.Equals(section, "variables", StringComparison.OrdinalIgnoreCase)
            ? "variables"
            : string.Equals(section, "code", StringComparison.OrdinalIgnoreCase)
                ? "code"
                : throw new ArgumentException("section 必须是 variables 或 code。", "section");
    }

    private string GetFilePath()
    {
        return _getCurrentFilePath == null
            ? string.Empty
            : _getCurrentFilePath() ?? string.Empty;
    }

    private static string GetLanguage(object editor, string filePath)
    {
        var extension = GetOptionalMember(editor, "extension") as string;
        if (string.IsNullOrWhiteSpace(extension))
            extension = Path.GetExtension(filePath);

        return string.IsNullOrWhiteSpace(extension)
            ? string.Empty
            : extension.TrimStart('.').ToLowerInvariant();
    }

    private static string NormalizeLineEndings(string text)
    {
        return text
            .Replace("\r\n", "\n")
            .Replace("\r", "\n")
            .Replace("\n", "\r\n");
    }

    private static bool ContainsNewLine(string text)
    {
        return text.IndexOf('\r') >= 0 || text.IndexOf('\n') >= 0;
    }

    private static int GetCaretOffset(object editor)
    {
        // The supplied CASS TextView already exposes its logical cursor as
        // public int Offset. Prefer that stable public API.
        var publicOffset = GetOptionalMember(editor, "Offset");
        if (publicOffset != null)
            return Convert.ToInt32(publicOffset);

        var caret = GetRequiredMember(editor, "Caret");
        return Convert.ToInt32(GetRequiredMember(caret, "Offset"));
    }

    private static void SetCaretOffset(object editor, int offset)
    {
        object ignored;
        if (TryInvoke(editor, "SetCaretOffset", new object[] { offset }, out ignored))
            return;

        var caret = GetRequiredMember(editor, "Caret");
        SetRequiredMember(caret, "Offset", offset);
    }

    private static SelectionRange GetSelectionRange(object editor)
    {
        var selection = GetOptionalMember(editor, "Selection");
        if (selection == null)
            return new SelectionRange(GetCaretOffset(editor), 0);

        var startValue = GetOptionalMember(selection, "StartOffset");
        var endValue = GetOptionalMember(selection, "EndOffset");
        if (startValue == null || endValue == null)
            return new SelectionRange(GetCaretOffset(editor), 0);

        var start = Convert.ToInt32(startValue);
        var end = Convert.ToInt32(endValue);
        if (end < start)
        {
            var temporary = start;
            start = end;
            end = temporary;
        }

        return new SelectionRange(start, end - start);
    }

    private static int GetDocumentLength(object editor)
    {
        var document = GetRequiredMember(editor, "Document");
        return Convert.ToInt32(GetRequiredMember(document, "TextLength"));
    }

    private static string GetDocumentText(object editor)
    {
        return GetDocumentText(editor, 0, GetDocumentLength(editor));
    }

    private static string GetDocumentText(object editor, int offset, int length)
    {
        var document = GetRequiredMember(editor, "Document");
        var result = InvokeRequiredMethod(
            document,
            "GetText",
            new object[] { offset, length });
        return result as string ?? string.Empty;
    }

    private static void RefreshEditor(Control editor)
    {
        object ignored;
        TryInvoke(editor, "BringCaretToViewAfterReplace", new object[0], out ignored);
        editor.Invalidate();
    }

    private static object GetRequiredMember(object target, string name)
    {
        var value = GetOptionalMember(target, name);
        if (value == null)
        {
            throw new MissingMemberException(
                target.GetType().FullName,
                name);
        }

        return value;
    }

    private static object GetOptionalMember(object target, string name)
    {
        var type = target.GetType();
        var property = type.GetProperty(name, InstanceMembers);
        if (property != null)
            return property.GetValue(target, null);

        var field = type.GetField(name, InstanceMembers);
        return field == null ? null : field.GetValue(target);
    }

    private static JObject EmptySchema() { return Schema(); }
    private static JObject StringProperty() { return new JObject { ["type"] = "string" }; }
    private static JObject IntegerProperty() { return new JObject { ["type"] = "integer" }; }
    private static JObject SectionProperty() { return new JObject { ["type"] = "string", ["enum"] = new JArray("variables", "code") }; }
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

    private static string GetString(JObject value, string name)
    {
        return value[name] == null ? throw new ArgumentException("缺少参数：" + name) : value[name].Value<string>();
    }

    private static string GetOptionalString(JObject value, string name)
    {
        return value[name] == null ? null : value[name].Value<string>();
    }

    private static void SetRequiredMember(object target, string name, object value)
    {
        var type = target.GetType();
        var property = type.GetProperty(name, InstanceMembers);
        if (property != null && property.CanWrite)
        {
            property.SetValue(target, value, null);
            return;
        }

        var field = type.GetField(name, InstanceMembers);
        if (field != null)
        {
            field.SetValue(target, value);
            return;
        }

        throw new MissingMemberException(type.FullName, name);
    }

    private static object InvokeRequiredMethod(
        object target,
        string name,
        object[] arguments)
    {
        object result;
        if (TryInvoke(target, name, arguments, out result))
            return result;

        throw new MissingMethodException(target.GetType().FullName, name);
    }

    private static bool TryInvoke(
        object target,
        string name,
        object[] arguments,
        out object result)
    {
        var method = target.GetType()
            .GetMethods(InstanceMembers)
            .FirstOrDefault(candidate =>
                candidate.Name == name &&
                candidate.GetParameters().Length == arguments.Length);

        if (method == null)
        {
            result = null;
            return false;
        }

        result = method.Invoke(target, arguments);
        return true;
    }

    private struct SelectionRange
    {
        public SelectionRange(int start, int length)
        {
            Start = start;
            Length = length;
        }

        public int Start { get; private set; }
        public int Length { get; private set; }
    }
}

}
