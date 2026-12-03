import { lazy, Suspense } from "react";
import { useT } from "../../i18n";
import type { CodeEditorProps } from "./MonacoEditor";

// Monaco is big; it loads only when an editor is first shown.
const Monaco = lazy(() => import("./MonacoEditor"));

export function CodeEditor(props: CodeEditorProps) {
  const t = useT();
  return (
    <Suspense fallback={<div className="monaco-host monaco-loading" style={{ height: props.height ?? 220 }}>{t("common.loadingEditor")}</div>}>
      <Monaco {...props} />
    </Suspense>
  );
}
