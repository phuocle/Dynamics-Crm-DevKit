import {
  App,
  applyDocumentTheme,
  applyHostStyleVariables,
} from '@modelcontextprotocol/ext-apps';
import { z } from 'zod/v4';

interface DialogInput {
  dialogTitle?: string;
  defaultText?: string;
  singleCheckboxLabel?: string;
  singleCheckboxDefault?: boolean;
  multiCheckboxOptions?: string[];
  lastSubmission?: {
    Action?: string;
    TextValue?: string;
    SingleCheckbox?: boolean;
    MultiCheckboxes?: string[];
  } | null;
}

const titleEl = document.getElementById('dialog-title') as HTMLElement;
const statusEl = document.getElementById('status-badge') as HTMLElement;
const textInput = document.getElementById('text-input') as HTMLInputElement;
const singleCheckbox = document.getElementById('single-checkbox') as HTMLInputElement;
const singleCheckboxLabel = document.getElementById('single-checkbox-label') as HTMLElement;
const multiContainer = document.getElementById('multi-checkbox-list') as HTMLElement;
const okBtn = document.getElementById('btn-ok') as HTMLButtonElement;
const cancelBtn = document.getElementById('btn-cancel') as HTMLButtonElement;
const outputEl = document.getElementById('result-output') as HTMLElement;

const btnOpenLink = document.getElementById('btn-open-link') as HTMLButtonElement;
const btnDownloadFile = document.getElementById('btn-download-file') as HTMLButtonElement;
const btnDisplayMode = document.getElementById('btn-display-mode') as HTMLButtonElement;
const btnSendLog = document.getElementById('btn-send-log') as HTMLButtonElement;
const btnReadResource = document.getElementById('btn-read-resource') as HTMLButtonElement;
const btnToggleAuxPane = document.getElementById('btn-toggle-aux-pane') as HTMLButtonElement;
const btnNewConvMsg = document.getElementById('btn-new-conv-msg') as HTMLButtonElement;
const btnTeardown = document.getElementById('btn-teardown') as HTMLButtonElement;

const defaultOptions = [
  'Option A - Progress',
  'Option B - Elicitation',
  'Option C - Logging',
  'Option D - Sampling',
];

function renderMultiCheckboxes(options: string[], selected: string[] = []): void {
  multiContainer.innerHTML = '';
  for (const opt of options) {
    const label = document.createElement('label');
    label.className = 'checkbox-item';
    const cb = document.createElement('input');
    cb.type = 'checkbox';
    cb.name = 'multi-option';
    cb.value = opt;
    cb.checked = selected.includes(opt);
    const span = document.createElement('span');
    span.textContent = opt;
    label.appendChild(cb);
    label.appendChild(span);
    multiContainer.appendChild(label);
  }
}

function applyDialogData(data: DialogInput | undefined): void {
  if (!data) return;
  if (data.dialogTitle) titleEl.textContent = data.dialogTitle;
  if (typeof data.defaultText === 'string') textInput.value = data.defaultText;
  if (data.singleCheckboxLabel) singleCheckboxLabel.textContent = data.singleCheckboxLabel;
  if (typeof data.singleCheckboxDefault === 'boolean') {
    singleCheckbox.checked = data.singleCheckboxDefault;
  }
  const opts = Array.isArray(data.multiCheckboxOptions) && data.multiCheckboxOptions.length > 0
    ? data.multiCheckboxOptions
    : defaultOptions;
  renderMultiCheckboxes(opts);
}

function showOutput(label: string, payload: unknown): void {
  statusEl.textContent = label;
  outputEl.hidden = false;
  outputEl.textContent = typeof payload === 'string'
    ? payload
    : JSON.stringify(payload, null, 2);
}

function readFormValues(action: 'ok' | 'cancel') {
  const checkedBoxes = Array.from(
    multiContainer.querySelectorAll<HTMLInputElement>('input[name="multi-option"]:checked')
  ).map((el) => el.value);

  return {
    action,
    textValue: textInput.value,
    singleCheckbox: singleCheckbox.checked,
    multiCheckboxes: checkedBoxes,
  };
}

renderMultiCheckboxes(defaultOptions, [defaultOptions[0]]);

const app = new App({ name: 'DynamicsCrm.DevKit.TestMCP', version: '4.44.44.44' }, {});

app.ontoolinput = ({ arguments: args }) => {
  const typed = args as { title?: string; defaultText?: string } | undefined;
  if (typed?.title) titleEl.textContent = typed.title;
  if (typed?.defaultText) textInput.value = typed.defaultText;
  statusEl.textContent = 'Tool input received';
};

app.ontoolinputpartial = ({ arguments: args }) => {
  statusEl.textContent = `Partial input (${Object.keys(args ?? {}).length} keys)`;
};

app.ontoolresult = (result) => {
  const data = result.structuredContent as DialogInput | undefined;
  applyDialogData(data);
  statusEl.textContent = 'Ready for user input';
};

app.ontoolcancelled = ({ reason }) => {
  showOutput('Tool cancelled', { event: 'toolcancelled', reason: reason ?? 'unspecified' });
};

app.onteardown = async () => {
  showOutput('Teardown requested', { event: 'ui/resource-teardown', timestamp: new Date().toISOString() });
  return {};
};

app.onhostcontextchanged = (ctx) => {
  if (ctx.theme) applyDocumentTheme(ctx.theme);
  if (ctx.styles?.variables) applyHostStyleVariables(ctx.styles.variables);
};

async function handleSubmit(action: 'ok' | 'cancel'): Promise<void> {
  const payload = readFormValues(action);
  okBtn.disabled = true;
  cancelBtn.disabled = true;
  statusEl.textContent = action === 'ok' ? 'Submitting OK...' : 'Submitting Cancel...';

  const caps = app.getHostCapabilities();
  const report: Record<string, unknown> = {
    submitted: payload,
    hostCapabilities: caps ?? {},
  };

  try {
    if (caps?.serverTools) {
      const serverRes = await app.callServerTool({
        name: 'test_mcp_app_submit',
        arguments: payload,
      });
      report.serverToolResult = serverRes.structuredContent ?? serverRes.content;
    }

    const summaryText =
      `[test_mcp_app] User clicked **${action.toUpperCase()}** | ` +
      `textbox="${payload.textValue}" | ` +
      `checkbox=${payload.singleCheckbox} | ` +
      `multi=[${payload.multiCheckboxes.join(', ')}]`;

    if (caps?.updateModelContext) {
      await app.updateModelContext({
        content: [{ type: 'text', text: summaryText }],
      });
      report.modelContextUpdated = true;
    }

    if (caps?.message) {
      await app.sendMessage({
        role: 'user',
        content: [{ type: 'text', text: summaryText }],
      });
      report.messageSent = true;
    }

    showOutput(action === 'ok' ? 'Submitted (OK)' : 'Cancelled', report);
  } catch (err) {
    showOutput('Error submitting', `Error: ${err instanceof Error ? err.message : String(err)}`);
  } finally {
    okBtn.disabled = false;
    cancelBtn.disabled = false;
  }
}

async function runAction(label: string, fn: () => Promise<unknown>): Promise<void> {
  try {
    statusEl.textContent = `Running ${label}...`;
    const result = await fn();
    showOutput(`${label}: OK`, result);
  } catch (err) {
    showOutput(`${label}: Error`, `Error: ${err instanceof Error ? err.message : String(err)}`);
  }
}

okBtn.addEventListener('click', () => void handleSubmit('ok'));
cancelBtn.addEventListener('click', () => void handleSubmit('cancel'));

btnOpenLink.addEventListener('click', () =>
  void runAction('openLink', async () => {
    const caps = app.getHostCapabilities();
    if (!caps?.openLinks) return { supported: false, reason: 'openLinks capability absent' };
    return await app.openLink({ url: 'https://modelcontextprotocol.io' });
  }));

btnDownloadFile.addEventListener('click', () =>
  void runAction('downloadFile', async () => {
    const caps = app.getHostCapabilities();
    if (!caps?.downloadFile) return { supported: false, reason: 'downloadFile capability absent' };
    const data = JSON.stringify({ exportedFrom: 'DynamicsCrm.DevKit.TestMCP', form: readFormValues('ok'), utc: new Date().toISOString() }, null, 2);
    return await app.downloadFile({
      contents: [
        {
          type: 'resource',
          resource: {
            uri: 'file:///test-mcp-export.json',
            mimeType: 'application/json',
            text: data,
          },
        },
      ],
    });
  }));

btnDisplayMode.addEventListener('click', () =>
  void runAction('requestDisplayMode', async () => {
    const ctx = app.getHostContext();
    const target = ctx?.displayMode === 'fullscreen' ? 'inline' : 'fullscreen';
    return await app.requestDisplayMode({ mode: target });
  }));

btnSendLog.addEventListener('click', () =>
  void runAction('sendLog', async () => {
    await app.sendLog({ level: 'info', logger: 'TestMCP.App', data: 'App-side log from dialog.ts' });
    return { sent: true, level: 'info' };
  }));

btnReadResource.addEventListener('click', () =>
  void runAction('readServerResource', async () => {
    const caps = app.getHostCapabilities();
    if (!caps?.serverResources) return { supported: false, reason: 'serverResources capability absent' };
    return await app.readServerResource({ uri: 'test://info' });
  }));

btnToggleAuxPane.addEventListener('click', () =>
  void runAction('toggle-aux-pane', async () => {
    return await app.request(
      {
        method: 'com.google.antigravity/toggle-aux-pane',
        params: { tabType: 'fileView', uri: 'file:///e:/src/github/Dynamics-Crm-DevKit/v5/DynamicsCrm.DevKit.TestMCP/MCP_CLIENT_TEST_CHECKLIST.md' },
      },
      z.object({ isError: z.boolean().optional() }).passthrough(),
    );
  }));

btnNewConvMsg.addEventListener('click', () =>
  void runAction('sendMessage(new)', async () => {
    const caps = app.getHostCapabilities();
    if (!caps?.message) return { supported: false, reason: 'message capability absent' };
    return await app.sendMessage({
      role: 'user',
      content: [{ type: 'text', text: '[test_mcp_app] Background conversation test from MCP App.' }],
      _meta: { 'com.google.antigravity/message': { target: 'new' } },
    } as Parameters<App['sendMessage']>[0]);
  }));

btnTeardown.addEventListener('click', () =>
  void runAction('requestTeardown', async () => {
    await app.requestTeardown();
    return { sent: true };
  }));

async function init(): Promise<void> {
  try {
    await app.connect();
    const ctx = app.getHostContext();
    if (ctx?.theme) applyDocumentTheme(ctx.theme);
    if (ctx?.styles?.variables) applyHostStyleVariables(ctx.styles.variables);
    const caps = app.getHostCapabilities();
    const capNames = caps ? Object.keys(caps).filter((k) => Boolean((caps as Record<string, unknown>)[k])) : [];
    statusEl.textContent = capNames.length > 0
      ? `Connected (${capNames.join(', ')})`
      : 'Connected';
  } catch (err) {
    statusEl.textContent = `Connect failed: ${err instanceof Error ? err.message : String(err)}`;
  }
}

void init();
