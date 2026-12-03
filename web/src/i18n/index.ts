import { create } from "zustand";
import { en } from "./en";
import { de } from "./de";

export type Lang = "en" | "de";
export type Key = keyof typeof en;
export type Dict = Record<Key, string>;

const dicts: Record<Lang, Dict> = { en, de };
const STORAGE = "midway.lang";

const initial = (localStorage.getItem(STORAGE) as Lang | null)
  ?? (navigator.language.toLowerCase().startsWith("de") ? "de" : "en");

export const useLang = create<{ lang: Lang; setLang: (l: Lang) => void }>(set => ({
  lang: initial,
  setLang: lang => { localStorage.setItem(STORAGE, lang); document.documentElement.lang = lang; set({ lang }); },
}));
document.documentElement.lang = initial;

export type T = (key: Key, vars?: Record<string, string | number>) => string;

function translate(lang: Lang, key: Key, vars?: Record<string, string | number>) {
  const s = dicts[lang][key];
  return vars ? s.replace(/\{(\w+)\}/g, (m, k: string) => (k in vars ? String(vars[k]) : m)) : s;
}

export function useT(): T {
  const lang = useLang(s => s.lang);
  return (key, vars) => translate(lang, key, vars);
}

/** For code outside React (toasts from the store). */
export const t: T = (key, vars) => translate(useLang.getState().lang, key, vars);
