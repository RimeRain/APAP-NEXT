import { zhCN, type UiStrings } from './zh-CN';

const LOCALES: Record<string, UiStrings> = {
  'zh-CN': zhCN
};

export function getUiStrings(locale?: string): UiStrings {
  if (locale && LOCALES[locale]) {
    return LOCALES[locale];
  }
  return zhCN;
}
