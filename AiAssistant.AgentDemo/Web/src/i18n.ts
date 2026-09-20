import enUS from "./locales/en-US.json";
import zhCN from "./locales/zh-CN.json";

type Locale = "zh-CN" | "en-US";
type TranslationKey = keyof typeof enUS;

const translations: Record<Locale, Record<TranslationKey, string>> = {
  "zh-CN": zhCN,
  "en-US": enUS
};

function detectSystemLocale(): Locale {
  if (typeof navigator === "undefined") return "en-US";

  const languages = navigator.languages?.length
    ? navigator.languages
    : [navigator.language];

  return languages.some((language) => language.toLowerCase().startsWith("zh"))
    ? "zh-CN"
    : "en-US";
}

export const locale = detectSystemLocale();
export const speechLanguage = locale;

export function t(key: TranslationKey, values?: Record<string, string>): string {
  const message = translations[locale][key];
  if (!values) return message;

  return Object.entries(values).reduce(
    (result, [name, value]) => result.replaceAll(`{${name}}`, value),
    message
  );
}
