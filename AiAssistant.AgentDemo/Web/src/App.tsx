import { useEffect, useMemo, useState } from "react";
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
  ThreadListItemPrimitive,
  ThreadListPrimitive,
  ThreadPrimitive,
  type ToolCallMessagePartComponent,
  useAuiState,
  useAui,
  useLocalRuntime,
  useRemoteThreadListRuntime,
  unstable_useSlashCommandAdapter,
  WebSpeechDictationAdapter
} from "@assistant-ui/react";
import { createLocalStorageAdapter } from "@assistant-ui/core/react";
import type { ThreadMessage } from "@assistant-ui/core";
import {
  MarkdownTextPrimitive,
  type CodeHeaderProps,
  type SyntaxHighlighterProps
} from "@assistant-ui/react-markdown";
import remarkGfm from "remark-gfm";
import hljs from "highlight.js";
import { SchematexDiagram } from "schematex/react";
import {
  ChevronDown,
  ChevronLeft,
  ChevronRight,
  Check,
  Copy,
  CornerDownLeft,
  FileText,
  Mic,
  Moon,
  History,
  Paperclip,
  Pencil,
  Plus,
  RefreshCw,
  ShieldCheck,
  ShieldOff,
  Sparkles,
  Square,
  Sun,
  Trash2,
  X
} from "lucide-react";
import { agentAdapter } from "./agent";
import { editorCommands } from "./bridge";
import { locale, speechLanguage, t } from "./i18n";
import { listSkills, type SkillSummary } from "./skills";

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
      <span>{language || t("code")}</span>
      <div>
        <button onClick={copyCode}>{copied ? <Check /> : <Copy />} {copied ? t("copied") : t("copy")}</button>
        <button onClick={insertCode}><CornerDownLeft /> {inserted ? t("inserted") : t("insertAtCursor")}</button>
      </div>
    </div>
  );
}

function SyntaxHighlighter({ components: { Pre, Code }, language, code }: SyntaxHighlighterProps) {
  const requestedLanguage = language === "unknown" ? "" : language;
  const highlighted = requestedLanguage && hljs.getLanguage(requestedLanguage)
    ? hljs.highlight(code, { language: requestedLanguage, ignoreIllegals: true })
    : hljs.highlightAuto(code);

  return (
    <Pre>
      <Code
        className={`hljs${highlighted.language ? ` language-${highlighted.language}` : ""}`}
        dangerouslySetInnerHTML={{ __html: highlighted.value }}
      />
    </Pre>
  );
}

function normalizePlcDiagramDsl(language: string, code: string) {
  const source = code.trim();
  if (language.toLowerCase() === "fbd") {
    const withHeader = /^fbd\b/i.test(source) ? source : `fbd\n${source}`;

    // Schematex does not accept a direct signal assignment such as
    // `Motor_Run = Out`; express the same connection through its MOVE block.
    return withHeader.replace(
      /^(\s*)([A-Za-z_]\w*)\s*=\s*(~?[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)?)\s*$/gm,
      "$1$2 = MOVE($3)"
    );
  }

  if (/^ladder\b/i.test(source)) return source;
  if (/^ld\b/i.test(source)) return source.replace(/^ld\b/i, "ladder");
  return `ladder\n${source}`;
}

function PlcDiagram({ language, code }: SyntaxHighlighterProps) {
  const dsl = normalizePlcDiagramDsl(language, code);
  const theme = document.documentElement.dataset.theme === "light" ? "default" : "dark";

  return (
    <div className="plc-diagram" role="img" aria-label={`${language.toUpperCase()} diagram`}>
      <SchematexDiagram dsl={dsl} theme={theme} padding={20} />
    </div>
  );
}

function MarkdownText() {
  return (
    <MarkdownTextPrimitive
      smooth
      defer
      remarkPlugins={[remarkGfm]}
      componentsByLanguage={{
        ld: { SyntaxHighlighter: PlcDiagram },
        ladder: { SyntaxHighlighter: PlcDiagram },
        fbd: { SyntaxHighlighter: PlcDiagram }
      }}
      components={{
        CodeHeader,
        SyntaxHighlighter,
        table: ({ node: _node, ...props }) => (
          <div className="markdown-table-scroll">
            <table {...props} />
          </div>
        )
      }}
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
    insert_at_cursor: t("toolInsertAtCursor"),
    replace_selection: t("toolReplaceSelection"),
    write_file: t("toolWriteFile"),
    run_command: t("toolRunCommand"),
    run_build: t("toolRunBuild"),
    run_tests: t("toolRunTests"),
    open_file: t("toolOpenFile"),
    save_document: t("toolSaveDocument")
  };
  const title = titles[toolName] ?? t("executeTool", { name: toolName });
  const code = typeof args.code === "string" ? args.code : "";
  const detail = code || JSON.stringify(args, null, 2);

  return (
    <section className="tool-approval-card">
      <div className="tool-approval-heading">
        <span>{title}</span>
        {approval?.approved === true && <small>{t("approved")}</small>}
        {approval?.approved === false && <small className="denied">{t("denied")}</small>}
      </div>
      {detail && detail !== "{}" && <pre><code>{detail}</code></pre>}
      {approval?.approved === undefined && (
        <div className="tool-approval-actions">
          <button
            type="button"
            className="deny-tool"
            onClick={() => respondToApproval({ approved: false, reason: t("approvalDeniedReason") })}
          >
            {t("deny")}
          </button>
          <button
            type="button"
            className="allow-tool"
            onClick={() => respondToApproval({ approved: true })}
          >
            {t("allow")}
          </button>
        </div>
      )}
      {result !== undefined && <div className="tool-result">{t("operationComplete")}</div>}
    </section>
  );
};

function AssistantMessage() {
  return (
    <MessagePrimitive.Root className="message assistant-message">
      <div className="message-avatar" aria-hidden="true"><Sparkles /></div>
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
          <ActionBarPrimitive.Copy><Copy />{t("copy")}</ActionBarPrimitive.Copy>
          <ActionBarPrimitive.Reload><RefreshCw />{t("regenerate")}</ActionBarPrimitive.Reload>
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
            <ActionBarPrimitive.Edit><Pencil />{t("edit")}</ActionBarPrimitive.Edit>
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
        <AttachmentPrimitive.Remove className="attachment-remove" title={t("removeAttachment")}>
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
      <ComposerPrimitive.AddAttachment className="composer-icon-button" title={t("addAttachment")} aria-label={t("addAttachment")}>
        <Paperclip />
      </ComposerPrimitive.AddAttachment>
      <AuiIf condition={(state) => state.thread.capabilities.dictation}>
        <AuiIf condition={(state) => state.composer.dictation == null}>
          <ComposerPrimitive.Dictate className="composer-icon-button" title={t("voiceInput")} aria-label={t("startVoiceInput")}>
            <Mic />
          </ComposerPrimitive.Dictate>
        </AuiIf>
        <AuiIf condition={(state) => state.composer.dictation != null}>
          <ComposerPrimitive.StopDictation className="composer-icon-button recording" title={t("stopVoiceInput")} aria-label={t("stopVoiceInput")}>
            <Square />
          </ComposerPrimitive.StopDictation>
        </AuiIf>
      </AuiIf>
      <span className="composer-spacer" />
      <AuiIf condition={(state) => !state.thread.isRunning}>
        <ComposerPrimitive.Send className="send-button" title={t("send")}><CornerDownLeft /></ComposerPrimitive.Send>
      </AuiIf>
      <AuiIf condition={(state) => state.thread.isRunning}>
        <ComposerPrimitive.Cancel className="cancel-button" title={t("stopGenerating")}><Square /></ComposerPrimitive.Cancel>
      </AuiIf>
    </div>
  );
}

const reservedCommands = new Set(["help", "skills", "skill", "mcp", "run", "build", "test"]);

function SlashCommandMenu() {
  const aui = useAui();
  const [skills, setSkills] = useState<SkillSummary[]>([]);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    let active = true;
    listSkills()
      .then((items) => {
        if (active) setSkills(items.filter((skill) => !reservedCommands.has(skill.name.toLowerCase())));
      })
      .catch(() => {
        if (active) setSkills([]);
      })
      .finally(() => {
        if (active) setLoading(false);
      });
    return () => { active = false; };
  }, []);

  const commands = useMemo(() => {
    const insert = (value: string) => () => {
      // The trigger action removes the active `/query` after this callback.
      // Restore the command on the next microtask so the trailing whitespace
      // closes the popover and the next Enter submits the message normally.
      queueMicrotask(() => {
        // A trailing space deliberately ends the slash trigger, including
        // commands that do not take arguments, so Enter and Tab behave alike.
        aui.composer.setText(`/${value} `);
      });
    };

    return [
      { id: "help", label: "/help", description: t("commandHelpDescription"), execute: insert("help") },
      { id: "skills", label: "/skills", description: t("commandSkillsDescription"), execute: insert("skills") },
      { id: "skill", label: "/skill", description: t("commandSkillDescription"), execute: insert("skill") },
      { id: "mcp", label: "/mcp", description: t("commandMcpDescription"), execute: insert("mcp") },
      { id: "run", label: "/run", description: t("commandRunDescription"), execute: insert("run") },
      { id: "build", label: "/build", description: t("commandBuildDescription"), execute: insert("build") },
      { id: "test", label: "/test", description: t("commandTestDescription"), execute: insert("test") },
      ...skills.map((skill) => ({
        id: skill.name,
        label: `/${skill.name}`,
        description: skill.description,
        execute: insert(skill.name)
      }))
    ];
  }, [aui, skills]);

  const slash = unstable_useSlashCommandAdapter({ commands, removeOnExecute: true });

  return (
    <ComposerPrimitive.Unstable_TriggerPopover
      char="/"
      adapter={slash.adapter}
      isLoading={loading}
      aria-label={t("commandMenuLabel")}
      className="slash-command-popover"
    >
      <ComposerPrimitive.Unstable_TriggerPopover.Action {...slash.action} />
      <ComposerPrimitive.Unstable_TriggerPopoverItems className="slash-command-list">
        {(items) => items.length > 0 ? items.map((item, index) => (
          <ComposerPrimitive.Unstable_TriggerPopoverItem
            key={item.id}
            item={item}
            index={index}
            className="slash-command-item"
          >
            <span className="slash-command-name">{item.label}</span>
            {item.description && <span className="slash-command-description">{item.description}</span>}
          </ComposerPrimitive.Unstable_TriggerPopoverItem>
        )) : (
          <div className="slash-command-empty">
            {loading ? t("commandsLoading") : t("noCommandSuggestions")}
          </div>
        )}
      </ComposerPrimitive.Unstable_TriggerPopoverItems>
    </ComposerPrimitive.Unstable_TriggerPopover>
  );
}

function Composer() {
  return (
    <ComposerPrimitive.Unstable_TriggerPopoverRoot>
      <div className="composer-command-root">
        <SlashCommandMenu />
        <ComposerPrimitive.Root className="composer">
          <ComposerPrimitive.AttachmentDropzone asChild>
            <div className="composer-dropzone">
              <ComposerAttachments />
              <ComposerPrimitive.Input
                autoFocus
                placeholder={t("messagePlaceholder")}
                rows={1}
                submitMode="enter"
              />
              <ComposerActions />
            </div>
          </ComposerPrimitive.AttachmentDropzone>
        </ComposerPrimitive.Root>
      </div>
    </ComposerPrimitive.Unstable_TriggerPopoverRoot>
  );
}

function EditComposer() {
  return (
    <MessagePrimitive.Root className="edit-message">
      <ComposerPrimitive.Root className="edit-composer">
        <ComposerPrimitive.Input autoFocus />
        <div className="edit-actions">
          <ComposerPrimitive.Cancel>{t("cancel")}</ComposerPrimitive.Cancel>
          <ComposerPrimitive.Send>{t("update")}</ComposerPrimitive.Send>
        </div>
      </ComposerPrimitive.Root>
    </MessagePrimitive.Root>
  );
}

function BranchPicker() {
  return (
    <BranchPickerPrimitive.Root hideWhenSingleBranch className="branch-picker">
      <BranchPickerPrimitive.Previous title={t("previousBranch")}><ChevronLeft /></BranchPickerPrimitive.Previous>
      <span><BranchPickerPrimitive.Number /> / <BranchPickerPrimitive.Count /></span>
      <BranchPickerPrimitive.Next title={t("nextBranch")}><ChevronRight /></BranchPickerPrimitive.Next>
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
    <ThreadPrimitive.ScrollToBottom className="scroll-bottom" title={t("scrollToBottom")}>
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
              <h1>{t("welcome")}</h1>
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
                <ThreadPrimitive.Suggestion prompt={t("explainSelectionPrompt")}>{t("explainSelection")}</ThreadPrimitive.Suggestion>
                <ThreadPrimitive.Suggestion prompt={t("refactorSelectionPrompt")}>{t("refactorSelection")}</ThreadPrimitive.Suggestion>
                <ThreadPrimitive.Suggestion prompt={t("inspectFilePrompt")}>{t("inspectFile")}</ThreadPrimitive.Suggestion>
              </div>
            </ThreadPrimitive.Empty>
          </ThreadPrimitive.ViewportFooter>
        </div>
      </ThreadPrimitive.Viewport>
    </ThreadPrimitive.Root>
  );
}

function ThreadListItem({ close }: { close: () => void }) {
  return (
    <ThreadListItemPrimitive.Root className="thread-list-item">
      <ThreadListItemPrimitive.Trigger className="thread-list-trigger" onClick={close}>
        <ThreadListItemPrimitive.Title fallback={t("newConversation")} />
      </ThreadListItemPrimitive.Trigger>
      <ThreadListItemPrimitive.Delete className="thread-list-delete" title={t("deleteConversation")} aria-label={t("deleteConversation")}>
        <Trash2 />
      </ThreadListItemPrimitive.Delete>
    </ThreadListItemPrimitive.Root>
  );
}

function ChatShell() {
  const [historyOpen, setHistoryOpen] = useState(false);
  const [fullAccess, setFullAccess] = useState(() =>
    window.localStorage.getItem("aiassistant.ide:full-access") === "true"
  );
  const [theme, setTheme] = useState<"dark" | "light">(() =>
    window.localStorage.getItem("aiassistant.ide:theme") === "light" ? "light" : "dark"
  );

  useEffect(() => {
    document.documentElement.lang = locale;
  }, []);

  useEffect(() => {
    document.documentElement.dataset.theme = theme;
    document.documentElement.style.colorScheme = theme;
    window.localStorage.setItem("aiassistant.ide:theme", theme);
  }, [theme]);

  useEffect(() => {
    window.localStorage.setItem("aiassistant.ide:full-access", String(fullAccess));
  }, [fullAccess]);

  return (
    <div className="chat-shell">
      <header className="chat-header">
        <button
          type="button"
          className="header-button"
          aria-label={t("conversationHistory")}
          title={t("conversationHistory")}
          onClick={() => setHistoryOpen((open) => !open)}
        >
          <History />
        </button>
        <div className="header-actions">
          <button
            type="button"
            className={`header-button access-button${fullAccess ? " full-access" : ""}`}
            aria-pressed={fullAccess}
            aria-label={fullAccess ? t("disableFullAccess") : t("enableFullAccess")}
            title={fullAccess ? t("fullAccessTitle") : t("auditModeTitle")}
            onClick={() => setFullAccess((enabled) => !enabled)}
          >
            {fullAccess ? <ShieldOff /> : <ShieldCheck />}
          </button>
          <button
            type="button"
            className="header-button"
            aria-label={theme === "dark" ? t("switchToLight") : t("switchToDark")}
            title={theme === "dark" ? t("switchToLight") : t("switchToDark")}
            onClick={() => setTheme((current) => current === "dark" ? "light" : "dark")}
          >
            {theme === "dark" ? <Sun /> : <Moon />}
          </button>
          <ThreadListPrimitive.New
            className="header-button"
            aria-label={t("newConversationAction")}
            title={t("newConversationAction")}
            onClick={() => setHistoryOpen(false)}
          >
            <Plus />
          </ThreadListPrimitive.New>
        </div>
      </header>

      {historyOpen && (
        <>
          <button className="history-backdrop" aria-label={t("closeConversationHistory")} onClick={() => setHistoryOpen(false)} />
          <ThreadListPrimitive.Root className="history-panel">
            <div className="history-heading">
              <strong>{t("conversationHistory")}</strong>
              <ThreadListPrimitive.New className="new-thread-button" onClick={() => setHistoryOpen(false)}>
                <Plus /> {t("newConversation")}
              </ThreadListPrimitive.New>
            </div>
            <div className="history-list">
              <ThreadListPrimitive.Items>
                {() => <ThreadListItem close={() => setHistoryOpen(false)} />}
              </ThreadListPrimitive.Items>
            </div>
          </ThreadListPrimitive.Root>
        </>
      )}

      <main className="chat-main"><Thread /></main>
    </div>
  );
}

const browserStorage = {
  getItem: async (key: string) => window.localStorage.getItem(key),
  setItem: async (key: string, value: string) => window.localStorage.setItem(key, value),
  removeItem: async (key: string) => window.localStorage.removeItem(key)
};

const threadListAdapter = createLocalStorageAdapter({
  storage: browserStorage,
  prefix: "aiassistant.ide:",
  titleGenerator: {
    async generateTitle(messages: readonly ThreadMessage[]) {
      const firstUserMessage = messages.find((message) => message.role === "user");
      const text = firstUserMessage?.content
        .filter((part) => part.type === "text")
        .map((part) => part.text)
        .join(" ")
        .trim();
      return text ? text.slice(0, 36) : t("newConversation");
    }
  }
});

function useChatRuntime() {
  const attachments = useMemo(() => new CompositeAttachmentAdapter([
    new SimpleImageAttachmentAdapter(),
    new SimpleTextAttachmentAdapter()
  ]), []);

  return useLocalRuntime(agentAdapter, {
    adapters: {
      attachments,
      dictation: WebSpeechDictationAdapter.isSupported()
        ? new WebSpeechDictationAdapter({ language: speechLanguage, interimResults: true })
        : undefined
    }
  });
}

export default function App() {
  const runtime = useRemoteThreadListRuntime({
    runtimeHook: useChatRuntime,
    adapter: threadListAdapter
  });

  return (
    <AssistantRuntimeProvider runtime={runtime}>
      <ChatShell />
    </AssistantRuntimeProvider>
  );
}
