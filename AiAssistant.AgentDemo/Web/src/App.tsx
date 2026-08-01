import { useState } from "react";
import {
  ActionBarPrimitive,
  AttachmentPrimitive,
  AuiIf,
  AssistantRuntimeProvider,
  BranchPickerPrimitive,
  ComposerPrimitive,
  ErrorPrimitive,
  MessagePrimitive,
  CompositeAttachmentAdapter,
  SimpleImageAttachmentAdapter,
  SimpleTextAttachmentAdapter,
  ThreadPrimitive,
  type ToolCallMessagePartComponent,
  useAuiState,
  useLocalRuntime,
  WebSpeechDictationAdapter
} from "@assistant-ui/react";
import {
  MarkdownTextPrimitive,
  type CodeHeaderProps
} from "@assistant-ui/react-markdown";
import {
  ChevronDown,
  ChevronLeft,
  ChevronRight,
  Check,
  Copy,
  CornerDownLeft,
  FileText,
  Mic,
  Paperclip,
  Pencil,
  RefreshCw,
  Square,
  X
} from "lucide-react";
import { deepSeekAdapter } from "./agent";
import { editorCommands } from "./bridge";

function CodeHeader({ language, code }: CodeHeaderProps) {
  const [copied, setCopied] = useState(false);
  const [inserted, setInserted] = useState(false);

  async function copyCode() {
    await navigator.clipboard.writeText(code);
    setCopied(true);
    window.setTimeout(() => setCopied(false), 1600);
  }

  async function insertCode() {
    await editorCommands.insertAtCursor(code);
    setInserted(true);
    window.setTimeout(() => setInserted(false), 1600);
  }

  return (
    <div className="code-toolbar">
      <span>{language || "代码"}</span>
      <div>
        <button onClick={copyCode}>{copied ? <Check /> : <Copy />} {copied ? "已复制" : "复制"}</button>
        <button onClick={insertCode}><CornerDownLeft /> {inserted ? "已插入" : "插入光标处"}</button>
      </div>
    </div>
  );
}

function MarkdownText() {
  return (
    <MarkdownTextPrimitive
      smooth
      defer
      components={{ CodeHeader }}
    />
  );
}

const ToolApprovalCard: ToolCallMessagePartComponent<Record<string, unknown>, unknown> = ({
  toolName,
  args,
  approval,
  respondToApproval,
  result
}) => {
  const titles: Record<string, string> = {
    insert_at_cursor: "在光标处插入代码",
    replace_selection: "替换当前选区",
    write_file: "写入文件",
    run_command: "运行命令",
    run_build: "运行项目构建",
    run_tests: "运行项目测试",
    open_file: "打开文件",
    save_document: "保存当前文档"
  };
  const title = titles[toolName] ?? `执行工具：${toolName}`;
  const code = typeof args.code === "string" ? args.code : "";
  const detail = code || JSON.stringify(args, null, 2);

  return (
    <section className="tool-approval-card">
      <div className="tool-approval-heading">
        <span>{title}</span>
        {approval?.approved === true && <small>已允许</small>}
        {approval?.approved === false && <small className="denied">已拒绝</small>}
      </div>
      {detail && detail !== "{}" && <pre><code>{detail}</code></pre>}
      {approval?.approved === undefined && (
        <div className="tool-approval-actions">
          <button
            type="button"
            className="deny-tool"
            onClick={() => respondToApproval({ approved: false, reason: "用户拒绝执行编辑操作" })}
          >
            拒绝
          </button>
          <button
            type="button"
            className="allow-tool"
            onClick={() => respondToApproval({ approved: true })}
          >
            允许
          </button>
        </div>
      )}
      {result !== undefined && <div className="tool-result">操作已完成</div>}
    </section>
  );
};

function AssistantMessage() {
  return (
    <MessagePrimitive.Root className="message assistant-message">
      <div className="message-column">
        <div className="message-content">
          <MessagePrimitive.Parts components={{
            Text: MarkdownText,
            tools: {
              by_name: {
                insert_at_cursor: ToolApprovalCard,
                replace_selection: ToolApprovalCard
              },
              Fallback: ToolApprovalCard
            }
          }} />
          <MessagePrimitive.Error>
            <ErrorPrimitive.Root className="message-error">
              <ErrorPrimitive.Message />
            </ErrorPrimitive.Root>
          </MessagePrimitive.Error>
        </div>
        <BranchPicker />
        <ActionBarPrimitive.Root hideWhenRunning className="message-actions">
          <ActionBarPrimitive.Copy><Copy />复制</ActionBarPrimitive.Copy>
          <ActionBarPrimitive.Reload><RefreshCw />重新生成</ActionBarPrimitive.Reload>
        </ActionBarPrimitive.Root>
      </div>
    </MessagePrimitive.Root>
  );
}

function UserMessage() {
  return (
    <MessagePrimitive.Root className="message user-message">
      <div className="message-column">
        <UserMessageAttachments />
        <div className="message-content user-content">
          <MessagePrimitive.Parts />
        </div>
        <div className="user-message-footer">
          <ActionBarPrimitive.Root hideWhenRunning className="message-actions user-actions">
            <ActionBarPrimitive.Edit><Pencil />编辑</ActionBarPrimitive.Edit>
          </ActionBarPrimitive.Root>
          <BranchPicker />
        </div>
      </div>
    </MessagePrimitive.Root>
  );
}

function AttachmentTile({ removable = false }: { removable?: boolean }) {
  return (
    <AttachmentPrimitive.Root className="attachment-tile">
      <div className="attachment-icon"><FileText /></div>
      <span className="attachment-name"><AttachmentPrimitive.Name /></span>
      {removable && (
        <AttachmentPrimitive.Remove className="attachment-remove" title="移除附件">
          <X />
        </AttachmentPrimitive.Remove>
      )}
    </AttachmentPrimitive.Root>
  );
}

function ComposerAttachments() {
  return (
    <div className="composer-attachments">
      <ComposerPrimitive.Attachments>{() => <AttachmentTile removable />}</ComposerPrimitive.Attachments>
    </div>
  );
}

function UserMessageAttachments() {
  return (
    <div className="message-attachments">
      <MessagePrimitive.Attachments>{() => <AttachmentTile />}</MessagePrimitive.Attachments>
    </div>
  );
}

function ComposerActions() {
  return (
    <div className="composer-actions">
      <ComposerPrimitive.AddAttachment className="composer-icon-button" title="添加附件" aria-label="添加附件">
        <Paperclip />
      </ComposerPrimitive.AddAttachment>
      <AuiIf condition={(state) => state.thread.capabilities.dictation}>
        <AuiIf condition={(state) => state.composer.dictation == null}>
          <ComposerPrimitive.Dictate className="composer-icon-button" title="语音输入" aria-label="开始语音输入">
            <Mic />
          </ComposerPrimitive.Dictate>
        </AuiIf>
        <AuiIf condition={(state) => state.composer.dictation != null}>
          <ComposerPrimitive.StopDictation className="composer-icon-button recording" title="停止语音输入" aria-label="停止语音输入">
            <Square />
          </ComposerPrimitive.StopDictation>
        </AuiIf>
      </AuiIf>
      <span className="composer-spacer" />
      <AuiIf condition={(state) => !state.thread.isRunning}>
        <ComposerPrimitive.Send className="send-button" title="发送"><CornerDownLeft /></ComposerPrimitive.Send>
      </AuiIf>
      <AuiIf condition={(state) => state.thread.isRunning}>
        <ComposerPrimitive.Cancel className="cancel-button" title="停止生成"><Square /></ComposerPrimitive.Cancel>
      </AuiIf>
    </div>
  );
}

function Composer() {
  return (
    <ComposerPrimitive.Root className="composer">
      <ComposerPrimitive.AttachmentDropzone asChild>
        <div className="composer-dropzone">
          <ComposerAttachments />
          <ComposerPrimitive.Input
            autoFocus
            placeholder="发送消息…"
            rows={1}
          />
          <ComposerActions />
        </div>
      </ComposerPrimitive.AttachmentDropzone>
    </ComposerPrimitive.Root>
  );
}

function EditComposer() {
  return (
    <MessagePrimitive.Root className="edit-message">
      <ComposerPrimitive.Root className="edit-composer">
        <ComposerPrimitive.Input autoFocus />
        <div className="edit-actions">
          <ComposerPrimitive.Cancel>取消</ComposerPrimitive.Cancel>
          <ComposerPrimitive.Send>更新</ComposerPrimitive.Send>
        </div>
      </ComposerPrimitive.Root>
    </MessagePrimitive.Root>
  );
}

function BranchPicker() {
  return (
    <BranchPickerPrimitive.Root hideWhenSingleBranch className="branch-picker">
      <BranchPickerPrimitive.Previous title="上一分支"><ChevronLeft /></BranchPickerPrimitive.Previous>
      <span><BranchPickerPrimitive.Number /> / <BranchPickerPrimitive.Count /></span>
      <BranchPickerPrimitive.Next title="下一分支"><ChevronRight /></BranchPickerPrimitive.Next>
    </BranchPickerPrimitive.Root>
  );
}

function ThreadMessage() {
  const role = useAuiState((state) => state.message.role);
  const isEditing = useAuiState((state) => state.message.composer.isEditing);
  if (isEditing) return <EditComposer />;
  return role === "user" ? <UserMessage /> : <AssistantMessage />;
}

function ScrollToBottom() {
  return (
    <ThreadPrimitive.ScrollToBottom className="scroll-bottom" title="滚动到底部">
      <ChevronDown />
    </ThreadPrimitive.ScrollToBottom>
  );
}

function Thread() {
  return (
    <ThreadPrimitive.Root className="thread">
      <ThreadPrimitive.Viewport
        className="thread-viewport"
        turnAnchor="top"
        autoScroll
      >
        <div className="thread-content">
          <ThreadPrimitive.Empty>
            <section className="welcome">
              <h1>今天我能帮你做什么？</h1>
            </section>
          </ThreadPrimitive.Empty>
          <div className="message-list">
            <ThreadPrimitive.Messages>{() => <ThreadMessage />}</ThreadPrimitive.Messages>
          </div>
          <ThreadPrimitive.ViewportFooter className="composer-wrap">
            <ScrollToBottom />
            <Composer />
            <ThreadPrimitive.Empty>
              <div className="suggestions">
                <ThreadPrimitive.Suggestion prompt="读取当前选中的代码并解释它">解释选中的代码</ThreadPrimitive.Suggestion>
                <ThreadPrimitive.Suggestion prompt="读取当前选区，重构代码并替换选区">重构当前选区</ThreadPrimitive.Suggestion>
                <ThreadPrimitive.Suggestion prompt="读取整个文档，找出潜在问题并给出改进代码">检查当前文件</ThreadPrimitive.Suggestion>
              </div>
            </ThreadPrimitive.Empty>
          </ThreadPrimitive.ViewportFooter>
        </div>
      </ThreadPrimitive.Viewport>
    </ThreadPrimitive.Root>
  );
}

export default function App() {
  const runtime = useLocalRuntime(deepSeekAdapter, {
    adapters: {
      attachments: new CompositeAttachmentAdapter([
        new SimpleImageAttachmentAdapter(),
        new SimpleTextAttachmentAdapter()
      ]),
      dictation: WebSpeechDictationAdapter.isSupported()
        ? new WebSpeechDictationAdapter({ language: "zh-CN", interimResults: true })
        : undefined
    }
  });

  return (
    <AssistantRuntimeProvider runtime={runtime}>
      <Thread />
    </AssistantRuntimeProvider>
  );
}
