using AiAssistant.UIControls;
using Newtonsoft.Json;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace AiAssistant.UITester
{
    public partial class Form1 : Form
    {
        public Form1()
        {
            this.Text = "AI Assistant Test Host";
            this.Size = new Size(800, 600);
            this.StartPosition = FormStartPosition.CenterScreen;

            string apiKey = "";
            string apiBaseUrl = "https://api.deepseek.com";
            string apiModel = "deepseek-v4-flash";
            string configPath = Path.Combine(Application.StartupPath, "config.json");

            if (File.Exists(configPath))
            {
                var configJson = File.ReadAllText(configPath);
                dynamic config = JsonConvert.DeserializeObject(configJson);
                apiKey = config.ApiKey;
                if (config.BaseUrl != null && !string.IsNullOrWhiteSpace((string)config.BaseUrl))
                    apiBaseUrl = config.BaseUrl;
                if (config.Model != null && !string.IsNullOrWhiteSpace((string)config.Model))
                    apiModel = config.Model;
            }
            else
            {
                MessageBox.Show(
                    "未找到 config.json 配置文件！\n请在程序运行目录下复制 config.example.json 并将其重命名为 config.json，填入你的真实 API Key 后重试。",
                    "配置错误",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }

            this.Size = new Size(1200, 700);
            this.StartPosition = FormStartPosition.CenterScreen;

            

            var splitContainer = new SplitContainer
            {
                Dock = DockStyle.Right,
                Width = 800,
                SplitterDistance = 400
            };

            var ieChatWidget = new AiChatHtmlWidget
            {
                Dock = DockStyle.Fill,
                ConnectionMode = AiConnectionMode.DirectOpenAI,
                DirectApiBaseUrl = apiBaseUrl,
                DirectApiKey = apiKey,
                DirectApiModel = apiModel
            };

            var webViewChatWidget = new AiChatWebViewWidget
            {
                Dock = DockStyle.Fill,
                ConnectionMode = AiConnectionMode.DirectOpenAI,
                DirectApiBaseUrl = apiBaseUrl,
                DirectApiKey = apiKey,
                DirectApiModel = apiModel
            };

            splitContainer.Panel1.Controls.Add(ieChatWidget);
            splitContainer.Panel2.Controls.Add(webViewChatWidget);

            var autoCompleteEditor = new AiAutoCompleteEditor
            {
                Dock = DockStyle.Fill,
                ConnectionMode = AiConnectionMode.DirectOpenAI,
                DirectApiBaseUrl = apiBaseUrl,
                DirectApiKey = apiKey,
                DirectApiModel = apiModel
            };

            if (string.IsNullOrEmpty(apiKey))
            {
                ieChatWidget.Enabled = false;
                webViewChatWidget.Enabled = false;
                autoCompleteEditor.Enabled = false;
            }

            // Bind events
            autoCompleteEditor.OnAiActionRequested += (sender, args) => webViewChatWidget.SendExternalMessage(args.Prompt);

            webViewChatWidget.OnInsertCodeRequested += (sender, args) =>
            {
                if (args.ReplaceSelection)
                    autoCompleteEditor.ReplaceSelectedText(args.Code);
                else
                    autoCompleteEditor.InsertTextAtCursor(args.Code);
            };

            ieChatWidget.OnInsertCodeRequested += (sender, args) =>
            {
                if (args.ReplaceSelection)
                    autoCompleteEditor.ReplaceSelectedText(args.Code);
                else
                    autoCompleteEditor.InsertTextAtCursor(args.Code);
            };

            // Bridge focus events
            autoCompleteEditor.OnFocusChatRequested += (s, e) => webViewChatWidget.FocusInput();
            webViewChatWidget.OnFocusEditorRequested += (s, e) => autoCompleteEditor.FocusEditor();

            this.Controls.Add(autoCompleteEditor);
            this.Controls.Add(splitContainer);
        }
    }
}
