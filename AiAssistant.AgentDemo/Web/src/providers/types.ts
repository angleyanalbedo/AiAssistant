export type ModelConfig = {
  provider: string;
  apiKey: string;
  baseUrl: string;
  model: string;
};

export type ModelContentPart =
  | { type: "text"; text: string }
  | { type: "image"; data: string };

export type ModelContent = string | ModelContentPart[] | null;

export type ModelToolCall = {
  id: string;
  name: string;
  arguments: Record<string, unknown>;
};

export type ModelMessage = {
  role: "system" | "user" | "assistant" | "tool";
  content: ModelContent;
  toolCalls?: ModelToolCall[];
  toolCallId?: string;
};

export type ModelTool = {
  name: string;
  description: string;
  parameters: Record<string, unknown>;
};

export type ModelCompletion = {
  text: string;
  toolCalls: ModelToolCall[];
};

export type ModelRequest = {
  config: ModelConfig;
  messages: ModelMessage[];
  tools: ModelTool[];
  signal: AbortSignal;
};

export interface ModelProvider {
  readonly id: string;
  stream(request: ModelRequest): AsyncGenerator<string, ModelCompletion, void>;
}
