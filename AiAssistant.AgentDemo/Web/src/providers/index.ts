import { openAiCompatibleProvider } from "./openAiCompatible";
import type { ModelProvider } from "./types";

const providers = new Map<string, ModelProvider>([
  [openAiCompatibleProvider.id, openAiCompatibleProvider],
  ["deepseek", openAiCompatibleProvider]
]);

export function getModelProvider(providerId?: string): ModelProvider {
  const normalized = providerId?.trim().toLowerCase() || "openai-compatible";
  const provider = providers.get(normalized);
  if (!provider) throw new Error(`不支持的模型 Provider：${providerId}`);
  return provider;
}

export type {
  ModelCompletion,
  ModelConfig,
  ModelContent,
  ModelContentPart,
  ModelMessage,
  ModelProvider,
  ModelRequest,
  ModelTool,
  ModelToolCall
} from "./types";
