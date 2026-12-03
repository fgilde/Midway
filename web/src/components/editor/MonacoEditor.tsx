import { useEffect, useRef } from "react";
import * as monaco from "monaco-editor";
import editorWorker from "monaco-editor/editor/editor.worker.js?worker";
import jsonWorker from "monaco-editor/language/json/json.worker.js?worker";

// Monaco needs its workers wired up explicitly under Vite: the base editor worker, plus the JSON
// language service so bodies get validation and formatting.
self.MonacoEnvironment = { getWorker: (_id, label) => (label === "json" ? new jsonWorker() : new editorWorker()) };

monaco.editor.defineTheme("midway", {
  base: "vs-dark", inherit: true,
  rules: [
    { token: "string.key.json", foreground: "c4b5fd" }, { token: "string.value.json", foreground: "86efac" },
    { token: "number", foreground: "fdba74" }, { token: "keyword.json", foreground: "67e8f9" },
  ],
  colors: {
    "editor.background": "#0e1117", "editor.lineHighlightBackground": "#151a24", "editorLineNumber.foreground": "#3a4256",
    "editorGutter.background": "#0e1117", "editor.selectionBackground": "#8b5cf640", "editorCursor.foreground": "#a78bfa",
  },
});

export interface CodeEditorProps {
  value: string;
  onChange: (v: string) => void;
  language: string;
  height?: number;
  readOnly?: boolean;
}

export default function MonacoEditor({ value, onChange, language, height = 220, readOnly }: CodeEditorProps) {
  const host = useRef<HTMLDivElement>(null);
  const editor = useRef<monaco.editor.IStandaloneCodeEditor | null>(null);
  const change = useRef(onChange);
  useEffect(() => { change.current = onChange; });

  useEffect(() => {
    const e = monaco.editor.create(host.current!, {
      value, language, theme: "midway", readOnly, automaticLayout: true, minimap: { enabled: false },
      fontSize: 12.5, fontFamily: 'ui-monospace, "Cascadia Code", "JetBrains Mono", Consolas, monospace',
      scrollBeyondLastLine: false, wordWrap: "on", tabSize: 2, renderLineHighlight: "line", lineNumbersMinChars: 3,
      padding: { top: 8, bottom: 8 }, fixedOverflowWidgets: true, scrollbar: { alwaysConsumeMouseWheel: false },
    });
    editor.current = e;
    const sub = e.onDidChangeModelContent(() => change.current(e.getValue()));
    return () => { sub.dispose(); e.getModel()?.dispose(); e.dispose(); };
    // Created once; value and language are synced below.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  useEffect(() => {
    const e = editor.current;
    if (e && e.getValue() !== value) e.setValue(value);
  }, [value]);

  useEffect(() => {
    const model = editor.current?.getModel();
    if (model) monaco.editor.setModelLanguage(model, language);
  }, [language]);

  return <div ref={host} className="monaco-host" style={{ height }} />;
}
