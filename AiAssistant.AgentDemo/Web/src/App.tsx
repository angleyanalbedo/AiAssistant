import { isValidElement, useState } from "react";
import {
  ActionBarPrimitive,
  AssistantRuntimeProvider,
  ComposerPrimitive,
  MessagePrimitive,
  ThreadPrimitive,
  useAui,
  useAuiState,
  useLocalRuntime
} from "@assistant-ui/react";
import ReactMarkdown from "react-markdown";
import rehypeHighlight from "rehype-highlight";
import remarkGfm from "remark-gfm";
import {
  Bot,
  Check,
  Copy,
  CornerDownLeft,
  RefreshCw,
  Square,
  User,
  WandSparkles
} from "lucide-react";
import { deepSeekAdapter } from "./agent";
import { editorCommands } from "./bridge";

function CodeBlock({ children }: { children?: React.ReactNode }) {
  const codeElement = isValidElement<{ children?: React.ReactNode; className?: string }>(children)
    ? children
    : null;
  const code = String(codeElement?.props.children ?? "").replace(/\n$/, "");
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
    <div className="code-shell">
      <div className="code-toolbar">
        <span>代码</span>
        <div>
          <button onClick={copyCode}>{copied ? <Check /> : <Copy />} {copied ? "已复制" : "复制"}</button>
          <button onClick={insertCode}><CornerDownLeft /> {inserted ? "已插入" : "插入光标处"}</button>
        </div>
      </div>
      <pre>
        <code className={codeElement?.props.className}>{code}</code>
      </pre>
    </div>
  );
}

function MarkdownText({ text }: { text: string }) {
  return (
    <ReactMarkdown
      remarkPlugins={[remarkGfm]}
      rehypePlugins={[rehypeHighlight]}
      components={{ pre: CodeBlock }}
    >
      {text}
    </ReactMarkdown>
  );
}

function AssistantMessage() {
  return (
    <MessagePrimitive.Root className="message assistant-message">
      <div className="avatar assistant-avatar"><Bot /></div>
      <div className="message-column">
        <div className="message-label">Agent</div>
        <div className="message-content">
          <MessagePrimitive.Parts components={{ Text: MarkdownText }} />
        </div>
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
      <div className="avatar user-avatar"><User /></div>
      <div className="message-column">
        <div className="message-label">你</div>
        <div className="message-content user-content">
          <MessagePrimitive.Parts />
        </div>
      </div>
    </MessagePrimitive.Root>
  );
}

function StopRunButton() {
  const aui = useAui();
  const isRunning = useAuiState((state) => state.thread.isRunning);

  if (!isRunning) return null;

  return (
    <button
      type="button"
      className="cancel-button"
      aria-label="停止生成"
      title="停止生成"
      onClick={() => aui.thread.cancelRun()}
    >
      <Square />
    </button>
  );
}

function Composer() {
  return (
    <ComposerPrimitive.Root className="composer">
      <ComposerPrimitive.Input
        autoFocus
        placeholder="让 Agent 读取选区、解释代码或执行修改…"
        rows={1}
      />
      <div className="composer-footer">
        <span><WandSparkles /> DeepSeek Agent · 可调用编辑器工具</span>
        <div>
          <StopRunButton />
          <ComposerPrimitive.Send className="send-button"><CornerDownLeft /></ComposerPrimitive.Send>
        </div>
      </div>
    </ComposerPrimitive.Root>
  );
}

function Thread() {
  return (
    <ThreadPrimitive.Root className="thread">
      <header className="app-header">
        <div className="brand-icon"><Bot /></div>
        <div>
          <strong>AI ASSISTANT</strong>
          <span>DEEPSEEK · EDITOR AGENT</span>
        </div>
        <div className="online" title="编辑器工具已连接"><i /></div>
      </header>
      <ThreadPrimitive.Viewport className="thread-viewport">
        <ThreadPrimitive.Empty>
          <section className="welcome">
            <div className="welcome-icon"><Bot /></div>
            <h1>开始编程对话</h1>
            <p>询问当前代码，或让 Agent 读取并修改编辑器。</p>
            <div className="suggestions">
              <ThreadPrimitive.Suggestion prompt="读取当前选中的代码并解释它">
                解释选中的代码
              </ThreadPrimitive.Suggestion>
              <ThreadPrimitive.Suggestion prompt="读取当前选区，重构代码并替换选区">
                重构当前选区
              </ThreadPrimitive.Suggestion>
              <ThreadPrimitive.Suggestion prompt="读取整个文档，找出潜在问题并给出改进代码">
                检查当前文件
              </ThreadPrimitive.Suggestion>
            </div>
          </section>
        </ThreadPrimitive.Empty>
        <ThreadPrimitive.Messages
          components={{
            AssistantMessage,
            UserMessage
          }}
        />
        <div className="composer-wrap"><Composer /></div>
      </ThreadPrimitive.Viewport>
    </ThreadPrimitive.Root>
  );
}

export default function App() {
  const runtime = useLocalRuntime(deepSeekAdapter);

  return (
    <AssistantRuntimeProvider runtime={runtime}>
      <Thread />
    </AssistantRuntimeProvider>
  );
}
