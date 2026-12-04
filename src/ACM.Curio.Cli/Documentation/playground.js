"use strict";

const form = document.querySelector("#sql-form");
const editor = document.querySelector("#sql-source");
const exampleSelect = document.querySelector("#example");
const loadButton = document.querySelector("#load-example");
const parseButton = document.querySelector("#parse-sql");
const explainButton = document.querySelector("#explain-sql");
const explanation = document.querySelector("#explain-result");
const plan = document.querySelector("#sql-plan");
const columns = document.querySelector("#sql-columns");
const planJson = document.querySelector("#sql-plan-json");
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
let errorLength = 1;

function invalidate(message = "SQL changed. Parse or explain again to inspect this version.") {
  generation++;
  controller?.abort();
  controller = null;
  errorOffset = null;
  result.setAttribute("aria-busy", "false");
  parseButton.disabled = false;
  explainButton.disabled = false;
  clearExplanation();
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
  invalidate("Example loaded. Parse syntax or explain SELECT against the demo schema; no query is executed.");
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
  errorLength = Number.isInteger(error.length) ? Math.max(1, error.length) : 1;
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

function clearExplanation() {
  explanation.hidden = true;
  plan.textContent = "";
  columns.textContent = "";
  planJson.textContent = "";
}

function showExplanation(value) {
  const lines = [];
  function visit(node, depth) {
    lines.push(`${"  ".repeat(depth)}${node.kind} — ${node.description}`);
    for (const input of node.inputs || []) visit(input, depth + 1);
  }
  visit(value.plan, 0);
  plan.textContent = lines.join("\n");
  columns.textContent = value.columns.map(column => `${column.name}: ${column.type || "untyped null"}${column.nullable ? " (nullable)" : " (not null)"}`).join("\n");
  planJson.textContent = JSON.stringify(value, null, 2);
  explanation.hidden = false;
}

async function inspectSql(event, mode = "parse") {
  event?.preventDefault();
  const explain = mode === "explain";
  document.querySelector("#ast-details").open = !explain;
  controller?.abort();
  const active = new AbortController();
  controller = active;
  const ticket = ++generation;
  errorOffset = null;
  editor.setAttribute("aria-invalid", "false");
  errorPanel.hidden = true;
  locationButton.disabled = true;
  statistics.replaceChildren();
  clearExplanation();
  ast.textContent = "Parsing…";
  result.setAttribute("aria-busy", "true");
  parseButton.disabled = true;
  explainButton.disabled = true;
  status.textContent = explain ? "Binding SELECT against the demo schema…" : "Parsing syntax locally…";
  status.dataset.state = "idle";
  const timeout = setTimeout(() => active.abort(), 5000);
  try {
    const response = await fetch(explain ? "/api/sql/explain" : "/api/sql/parse", {
      method: "POST", headers: { "Content-Type": "text/plain; charset=utf-8" },
      body: editor.value, signal: active.signal, credentials: "same-origin", cache: "no-store"
    });
    const data = await response.json();
    if (ticket !== generation) return;
    showStatistics(data.statistics);
    if (data.ast) ast.textContent = JSON.stringify(data.ast, null, 2);
    if (!response.ok || data.success !== true) {
      if (!data.ast) ast.textContent = "No AST: the statement was not accepted.";
      showError(data.error);
      return;
    }
    ast.textContent = JSON.stringify(data.ast, null, 2);
    if (explain) showExplanation(data.explanation);
    status.textContent = explain ? "SELECT bound against the demo schema. No query was executed; no rows were read." : `Syntax accepted: ${data.ast.kind}. No names/types were bound; nothing was executed.`;
    status.dataset.state = "success";
  } catch (error) {
    if (ticket !== generation) return;
    ast.textContent = "No AST available.";
    showError({ message: error.name === "AbortError" ? "Playground request cancelled or timed out. Try again." : "Could not reach the local playground API. Check that the docs server is running and try again." });
  } finally {
    clearTimeout(timeout);
    if (ticket === generation) {
      controller = null;
      result.setAttribute("aria-busy", "false");
      parseButton.disabled = false;
      explainButton.disabled = false;
    }
  }
}

form.addEventListener("submit", event => inspectSql(event));
explainButton.addEventListener("click", event => inspectSql(event, "explain"));
editor.addEventListener("input", () => invalidate());
editor.addEventListener("keydown", event => {
  if ((event.ctrlKey || event.metaKey) && event.key === "Enter") inspectSql(event);
});
loadButton.addEventListener("click", loadExample);
locationButton.addEventListener("click", () => {
  if (errorOffset === null) return;
  editor.focus();
  editor.setSelectionRange(errorOffset, Math.min(editor.value.length, errorOffset + errorLength));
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
    exampleSelect.value = examples.some(item => item.id === requested) ? requested : "select-explain";
    exampleSelect.disabled = false;
    loadButton.disabled = false;
    loadExample();
  } catch {
    invalidate("Examples could not load. You can still type a SQL statement and parse it.");
  }
}
async function loadDemoSchema() {
  const target = document.querySelector("#demo-schema");
  try {
    const response = await fetch("/assets/sql-demo-schema.json", { cache: "no-store" });
    if (!response.ok) throw new Error("Schema unavailable");
    const schema = await response.json();
    target.textContent = schema.tables.map(table => `${table.name} (\n${table.columns.map(column => `  ${column.name}: ${column.type}${column.nullable ? " NULL" : " NOT NULL"}`).join(",\n")}\n)`).join("\n\n");
  } catch {
    target.textContent = "Demo schema unavailable. Check the docs server and reload.";
  }
}
initialize();
loadDemoSchema();
