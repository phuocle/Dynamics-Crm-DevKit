import { build } from 'esbuild';
import { mkdirSync, writeFileSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = dirname(fileURLToPath(import.meta.url));
const distDir = resolve(__dirname, 'dist');
mkdirSync(distDir, { recursive: true });

const result = await build({
  entryPoints: [resolve(__dirname, 'src', 'dialog.ts')],
  bundle: true,
  minify: true,
  format: 'iife',
  target: ['es2022'],
  write: false,
});

const jsCode = result.outputFiles[0].text;

const html = `<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1" />
  <title>MCP App Test Dialog</title>
  <style>
    *, *::before, *::after { box-sizing: border-box; }
    body {
      margin: 0;
      padding: 16px;
      background: var(--color-background-primary, #ffffff);
      color: var(--color-text-primary, #1f2328);
      font-family: var(--font-sans, -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif);
      font-size: 14px;
      line-height: 1.5;
    }
    .dialog-card {
      max-width: 520px;
      margin: 0 auto;
      background: var(--color-background-secondary, #f6f8fa);
      border: 1px solid var(--color-border-primary, #d0d7de);
      border-radius: 10px;
      padding: 16px 18px;
    }
    .dialog-header {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 12px;
      margin-bottom: 14px;
      padding-bottom: 10px;
      border-bottom: 1px solid var(--color-border-secondary, #e5e7eb);
    }
    .dialog-title {
      margin: 0;
      font-size: 16px;
      font-weight: 600;
    }
    .status-badge {
      font-size: 11px;
      padding: 2px 8px;
      border-radius: 999px;
      background: var(--color-background-info, #ddf4ff);
      color: var(--color-text-info, #0969da);
      border: 1px solid var(--color-border-info, #54aeff);
      white-space: nowrap;
    }
    .field {
      margin-bottom: 14px;
    }
    .field-label {
      display: block;
      font-weight: 600;
      margin-bottom: 6px;
      font-size: 13px;
    }
    .text-input {
      width: 100%;
      padding: 8px 10px;
      border-radius: 6px;
      border: 1px solid var(--color-border-primary, #d0d7de);
      background: var(--color-background-primary, #ffffff);
      color: var(--color-text-primary, #1f2328);
      font-size: 14px;
    }
    .text-input:focus {
      outline: 2px solid var(--color-ring-primary, #0969da);
      outline-offset: 1px;
    }
    .checkbox-item {
      display: flex;
      align-items: center;
      gap: 8px;
      cursor: pointer;
      padding: 4px 0;
      user-select: none;
    }
    .checkbox-group {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(190px, 1fr));
      gap: 4px 12px;
      padding: 8px 10px;
      border-radius: 6px;
      background: var(--color-background-primary, #ffffff);
      border: 1px solid var(--color-border-secondary, #e5e7eb);
    }
    .actions {
      display: flex;
      justify-content: flex-end;
      gap: 8px;
      margin-top: 16px;
      padding-top: 12px;
      border-top: 1px solid var(--color-border-secondary, #e5e7eb);
    }
    .ext-grid {
      display: flex;
      flex-wrap: wrap;
      gap: 6px;
      margin-top: 10px;
      padding-top: 10px;
      border-top: 1px dashed var(--color-border-secondary, #e5e7eb);
    }
    .btn-mini {
      padding: 4px 10px;
      border-radius: 5px;
      font-size: 11px;
      font-weight: 500;
      cursor: pointer;
      border: 1px solid var(--color-border-primary, #d0d7de);
      background: var(--color-background-primary, #ffffff);
      color: var(--color-text-primary, #1f2328);
    }
    .btn {
      padding: 7px 16px;
      border-radius: 6px;
      font-size: 13px;
      font-weight: 600;
      cursor: pointer;
      border: 1px solid var(--color-border-primary, #d0d7de);
    }
    .btn:disabled {
      opacity: 0.6;
      cursor: not-allowed;
    }
    .btn-cancel {
      background: var(--color-background-primary, #ffffff);
      color: var(--color-text-primary, #1f2328);
    }
    .btn-ok {
      background: #0969da;
      color: #ffffff;
      border-color: #0969da;
    }
    .result-output {
      margin-top: 12px;
      padding: 10px;
      border-radius: 6px;
      background: var(--color-background-primary, #ffffff);
      border: 1px solid var(--color-border-secondary, #e5e7eb);
      font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
      font-size: 12px;
      white-space: pre-wrap;
      word-break: break-word;
      max-height: 220px;
      overflow: auto;
    }
  </style>
</head>
<body>
  <div class="dialog-card">
    <div class="dialog-header">
      <h2 id="dialog-title" class="dialog-title">MCP App Test Dialog</h2>
      <span id="status-badge" class="status-badge">Connecting...</span>
    </div>

    <div class="field">
      <label class="field-label" for="text-input">Textbox</label>
      <input id="text-input" class="text-input" type="text" value="Hello MCP App" placeholder="Enter text here..." />
    </div>

    <div class="field">
      <span class="field-label">Single Checkbox</span>
      <label class="checkbox-item">
        <input id="single-checkbox" type="checkbox" checked />
        <span id="single-checkbox-label">Enable confirmation flag</span>
      </label>
    </div>

    <div class="field">
      <span class="field-label">Multiple Checkboxes</span>
      <div id="multi-checkbox-list" class="checkbox-group"></div>
    </div>

    <div class="actions">
      <button id="btn-cancel" type="button" class="btn btn-cancel">Cancel</button>
      <button id="btn-ok" type="button" class="btn btn-ok">OK</button>
    </div>

    <div class="ext-grid" aria-label="Extended MCP App Tests">
      <button id="btn-open-link" type="button" class="btn-mini">Open Link</button>
      <button id="btn-download-file" type="button" class="btn-mini">Download JSON</button>
      <button id="btn-display-mode" type="button" class="btn-mini">Display Mode</button>
      <button id="btn-send-log" type="button" class="btn-mini">Send Log</button>
      <button id="btn-read-resource" type="button" class="btn-mini">Read Resource</button>
      <button id="btn-toggle-aux-pane" type="button" class="btn-mini">Toggle Aux Pane</button>
      <button id="btn-new-conv-msg" type="button" class="btn-mini">Msg (New Conv)</button>
      <button id="btn-teardown" type="button" class="btn-mini">Teardown</button>
    </div>

    <pre id="result-output" class="result-output" hidden></pre>
  </div>
  <script>${jsCode}</script>
</body>
</html>
`;

writeFileSync(resolve(distDir, 'dialog.html'), html, 'utf8');
console.log(`Built dist/dialog.html (${html.length} bytes)`);
