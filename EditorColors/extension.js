'use strict';
const vscode = require('vscode');
const { execFile } = require('node:child_process');
const { promisify } = require('node:util');
const exe = 'D:/CSharp/LuaAnalyzer/LuaAnalyzer/bin/Delivery/win-x64/LuaAnalyzer.exe';

exports.activate = async function (context) {
  const { window, workspace, commands } = vscode;
  const { stdout } = await promisify(execFile)(exe, ['--editor-colors'], { windowsHide: true, timeout: 15000 });
  const palette = JSON.parse(stdout);
  const styles = new Map();
  for (const [kind, color] of Object.entries(palette)) {
    if (!/^#[0-9a-f]{6}$/i.test(color)) throw Error('Invalid color: ' + kind);
    const style = window.createTextEditorDecorationType({ color, rangeBehavior: vscode.DecorationRangeBehavior.ClosedClosed });
    context.subscriptions.push(style);
    styles.set(kind, style);
  }
  const events = window.createOutputChannel('LuaAnalyzer Navigation', { log: true });
  context.subscriptions.push(events);
  const identities = new WeakMap();
  let serial = 0;
  function trace(event, doc) {
    if (!doc || !supported(doc)) return;
    if (!identities.has(doc)) identities.set(doc, ++serial);
    events.info(`${event} doc=${identities.get(doc)} version=${doc.version} lines=${doc.lineCount}`);
  }
  const states = new Map();
  const recent = new Map();
  function close(doc) {
    const state = states.get(doc);
    if (!state) return;
    clearTimeout(state.timer);
    clearTimeout(state.scroll);
    states.delete(doc);
    if (!state.data || state.version !== doc.version || doc.isDirty || !/\.lua$/i.test(doc.fileName)) return;
    const key = doc.uri.toString();
    recent.set(key, { text: doc.getText(), data: state.data, time: Date.now(), language: doc.languageId });
    if (recent.size > 6) recent.delete(recent.keys().next().value);
  }
  const supported = d => d.uri.scheme === 'file' && (d.languageId === 'lua' || /\.(lua|proto)$/i.test(d.fileName));
  function paint(editor, state) {
    if (!state.data || editor.document.version !== state.version || !window.visibleTextEditors.includes(editor)) return;
    const started = Date.now();
    const ranges = new Map();
    const visible = editor.visibleRanges;
    let last = -1;
    for (const r of visible) for (let line = Math.max(last + 1, r.start.line - 25); line <= r.end.line + 25; line++) {
      last = line;
      const items = state.data.get(line);
      if (!items) continue;
      for (const [col, length, kind] of items) {
        if (!ranges.has(kind)) ranges.set(kind, []);
        ranges.get(kind).push(new vscode.Range(line, col, line, col + length));
      }
    }
    for (const [kind, style] of styles) editor.setDecorations(style, ranges.get(kind) || []);
    if (state.lastEditor !== editor || Date.now() - started > 10) trace(`decorationsSubmitted ms=${Date.now()-started}`, editor.document);
    state.lastEditor = editor;
  }
  function schedule(doc, delay = 80, retry = 0) {
    if (!supported(doc) || !window.visibleTextEditors.some(e => e.document === doc)) return;
    const old = states.get(doc);
    if (old) clearTimeout(old.timer);
    const state = { version: doc.version };
    states.set(doc, state);
    state.timer = setTimeout(async () => {
      try {
        const legend = await commands.executeCommand('vscode.provideDocumentSemanticTokensLegend', doc.uri);
        if (!legend) throw Error('Waiting for language server');
        const tokens = await commands.executeCommand('vscode.provideDocumentSemanticTokens', doc.uri);
        if (!tokens) throw Error('Waiting for semantic tokens');
        if (states.get(doc) !== state || doc.version !== state.version) return;
        const rows = new Map();
        let line = 0, col = 0;
        const data = tokens.data;
        for (let i = 0; i + 4 < data.length; i += 5) {
          line += data[i];
          col = (data[i] ? 0 : col) + data[i + 1];
          const kind = legend.tokenTypes[data[i + 3]];
          if (!styles.has(kind)) continue;
          if (!rows.has(line)) rows.set(line, []);
          rows.get(line).push([col, data[i + 2], kind]);
        }
        state.data = rows;
        for (const editor of window.visibleTextEditors) if (editor.document === doc) paint(editor, state);
      } catch (error) {
        if (states.get(doc) !== state) return;
        states.delete(doc);
        if (retry < 12) schedule(doc, Math.min(5000, 250 * 2 ** retry), retry + 1);
        else console.warn('LuaAnalyzer colors:', error.message);
      }
    }, delay);
  }
  function sync() {
    const docs = new Set(window.visibleTextEditors.map(e => e.document));
    // Hidden tabs still own their document and token data until close.
    for (const [doc, state] of states) {
      if (!docs.has(doc)) clearTimeout(state.scroll);
    }
    for (const doc of docs) {
      let state = states.get(doc);
      if (!state && supported(doc)) {
        const key = doc.uri.toString();
        const cached = recent.get(key);
        recent.delete(key);
        if (cached && cached.language === doc.languageId && Date.now() - cached.time < 120000 && cached.text === doc.getText()) {
          state = { version: doc.version, data: cached.data };
          states.set(doc, state);
        }
      }
      if (!state || state.version !== doc.version) schedule(doc);
      else if (state.data) for (const e of window.visibleTextEditors) if (e.document === doc) paint(e, state);
    }
  }
  context.subscriptions.push(workspace.onDidOpenTextDocument(doc => trace('open', doc)),
    window.onDidChangeActiveTextEditor(editor => trace('active', editor?.document)),
    window.onDidChangeVisibleTextEditors(editors => {
      for (const e of editors) trace('visible', e.document);
      sync();
    }),
    window.onDidChangeTextEditorVisibleRanges(({ textEditor }) => {
      const state = states.get(textEditor.document);
      if (!state) return;
      clearTimeout(state.scroll);
      state.scroll = setTimeout(() => { if (states.get(textEditor.document) === state) paint(textEditor, state); }, 35);
    }),
    workspace.onDidChangeTextDocument(e => { if (e.contentChanges.length) schedule(e.document, 250); }),
    workspace.onDidCloseTextDocument(close),
    { dispose() { for (const s of states.values()) { clearTimeout(s.timer); clearTimeout(s.scroll); } states.clear(); } });
  sync();
};
