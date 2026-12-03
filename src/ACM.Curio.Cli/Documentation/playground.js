"use strict";

const form = document.querySelector("#sql-form");
const editor = document.querySelector("#sql-source");
const exampleSelect = document.querySelector("#example");
const loadButton = document.querySelector("#load-example");
const parseButton = document.querySelector("#parse-sql");
const reference = document.querySelector("#statement-reference");
const result = document.querySelector("#parse-result");
const status = document.querySelector("#parse-status");
const errorPanel = document.querySelector("#parse-error");
const errorContext = document.querySelector("#error-context");
const locationButton = document.querySelector("#show-location");
const statistics = document.querySelector("#parse-statistics");
const ast = document.querySelector("#sql-ast");
let examples = [];
let generation = 0;
let controller = null;
let errorOffset = null;

function invalidate(message = "SQL changed. Parse again to inspect this version.") {
  generation++;
  controller?.abort();
  controller = null;
  errorOffset = null;
  result.setAttribute("aria-busy", "false");
  parseButton.disabled = false;
  status.textContent = message;
  status.dataset.state = "idle";
  editor.setAttribute("aria-invalid", "false");
  errorPanel.hidden = true;
  locationButton.disabled = true;
  statistics.replaceChildren();
  ast.textContent = "No statement parsed yet.";
}

function loadExample() {
  const example = examples.find(item => item.id === exampleSelect.value);
  if (!example) return;
  editor.value = example.sql;
  reference.href = example.reference;
  invalidate("Example loaded. Parse to inspect syntax; no database is opened.");
}

function showStatistics(values) {
  statistics.replaceChildren();
  const labels = { evaluations: "Requests", ruleEvaluations: "Node evaluations", memoHits: "Memo hits", memoEntries: "Memo entries" };
  for (const [key, label] of Object.entries(labels)) {
    if (!Number.isInteger(values?.[key])) continue;
    const group = document.createElement("div");
    const term = document.createElement("dt");
    const value = document.createElement("dd");
    term.textContent = label;
    value.textContent = values[key].toLocaleString();
    group.append(term, value);
    statistics.append(group);
  }
}

function showError(error) {
  status.textContent = error?.message || "The parse request failed. Try again.";
  status.dataset.state = "error";
  if (!Number.isInteger(error?.offset) || error.offset < 0 || error.offset > editor.value.length) return;
  errorOffset = error.offset;
  editor.setAttribute("aria-invalid", "true");
  // Match the parser's UTF-16 indexing and CR/LF/CRLF line conventions.
  const lines = editor.value.split(/\r\n|\r|\n/);
  const line = lines[Math.max(0, (error.line || 1) - 1)] || "";
  const column = Math.max(0, (error.column || 1) - 1);
  const left = Math.max(0, column - 80);
  const excerpt = line.slice(left, left + 160).replace(/\t/g, " ");
  errorContext.textContent = `${error.line}:${error.column} (UTF-16 offset ${error.offset})\n${left ? "…" : ""}${excerpt}\n${" ".repeat(column - left + (left ? 1 : 0))}^`;
  errorPanel.hidden = false;
  locationButton.disabled = false;
}

async function parseSql(event) {
  event?.preventDefault();
  controller?.abort();
  const active = new AbortController();
  controller = active;
  const ticket = ++generation;
  errorOffset = null;
  editor.setAttribute("aria-invalid", "false");
  errorPanel.hidden = true;
  locationButton.disabled = true;
  statistics.replaceChildren();
  ast.textContent = "Parsing…";
  result.setAttribute("aria-busy", "true");
  parseButton.disabled = true;
  status.textContent = "Parsing syntax locally…";
  status.dataset.state = "idle";
  const timeout = setTimeout(() => active.abort(), 5000);
  try {
    const response = await fetch("/api/sql/parse", {
      method: "POST", headers: { "Content-Type": "text/plain; charset=utf-8" },
      body: editor.value, signal: active.signal, credentials: "same-origin", cache: "no-store"
    });
    const data = await response.json();
    if (ticket !== generation) return;
    showStatistics(data.statistics);
    if (!response.ok || data.success !== true) {
      ast.textContent = "No AST: the statement was not accepted.";
      showError(data.error);
      return;
    }
    ast.textContent = JSON.stringify(data.ast, null, 2);
    status.textContent = `Syntax accepted: ${data.ast.kind}. No names/types were bound; nothing was executed.`;
    status.dataset.state = "success";
  } catch (error) {
    if (ticket !== generation) return;
    ast.textContent = "No AST available.";
    showError({ message: error.name === "AbortError" ? "Parse request cancelled or timed out. Try again." : "Could not reach the local parser. Check that the docs server is running and try again." });
  } finally {
    clearTimeout(timeout);
    if (ticket === generation) {
      controller = null;
      result.setAttribute("aria-busy", "false");
      parseButton.disabled = false;
    }
  }
}

form.addEventListener("submit", parseSql);
editor.addEventListener("input", () => invalidate());
editor.addEventListener("keydown", event => {
  if ((event.ctrlKey || event.metaKey) && event.key === "Enter") parseSql(event);
});
loadButton.addEventListener("click", loadExample);
locationButton.addEventListener("click", () => {
  if (errorOffset === null) return;
  editor.focus();
  editor.setSelectionRange(errorOffset, Math.min(editor.value.length, errorOffset + 1));
});

async function initialize() {
  try {
    const response = await fetch("/assets/sql-examples.json", { cache: "no-store" });
    if (!response.ok) throw new Error("Examples unavailable");
    examples = await response.json();
    exampleSelect.replaceChildren();
    for (const example of examples) {
      const option = document.createElement("option");
      option.value = example.id;
      option.textContent = example.label;
      exampleSelect.append(option);
    }
    const requested = new URLSearchParams(location.search).get("example");
    exampleSelect.value = examples.some(item => item.id === requested) ? requested : "select";
    exampleSelect.disabled = false;
    loadButton.disabled = false;
    loadExample();
  } catch {
    invalidate("Examples could not load. You can still type a SQL statement and parse it.");
  }
}
initialize();
