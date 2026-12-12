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
const astJson = document.querySelector("#sql-ast-json");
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
  astJson.textContent = "";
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
  plan.replaceChildren();
  columns.textContent = "";
  planJson.textContent = "";
}

function humanize(value) {
  return value.replace(/([a-z])([A-Z])/g, "$1 $2").replace(/^./, letter => letter.toUpperCase());
}

function showAst(value) {
  const labels = { items: "Selected columns", from: "Read from", joins: "Joins", where: "Keep matching rows", orderBy: "Order results", limit: "Limit results", condition: "Condition", left: "Left operand", right: "Right operand", parts: "Name", terms: "Sort columns", count: "Row limit", alias: "Alias", expression: "Expression" };
  function visit(node, label) {
    if (Array.isArray(node)) {
      return createTreeNode(label, `${node.length} ${node.length === 1 ? "item" : "items"}`, node.map((child, index) => visit(child, `Item ${index + 1}`)));
    }
    if (node === null || typeof node !== "object") return createTreeNode(label, String(node));
    if (node.kind === "column" || node.parts || node.text !== undefined) {
      const text = node.span ? editor.value.slice(node.span.start, node.span.end) : (node.text || node.parts.map(part => part.text).join("."));
      return createTreeNode(label, text);
    }
    const children = Object.entries(node)
      .filter(([key, child]) => key !== "span" && key !== "kind" && child !== null && (!Array.isArray(child) || child.length > 0))
      .filter(([, child]) => typeof child === "object")
      .map(([key, child]) => visit(child, labels[key] || humanize(key)));
    const properties = Object.entries(node)
      .filter(([key, child]) => key !== "kind" && child !== null && typeof child !== "object")
      .map(([key, child]) => `${humanize(key)}: ${child}`);
    // Show the author's SQL instead of serialized source offsets and punctuation.
    const excerpt = node.span ? editor.value.slice(node.span.start, node.span.end).trim() : "";
    return createTreeNode(node.kind ? `${label} · ${humanize(node.kind)}` : label, label === "Statement" ? "Clauses in source order" : excerpt || properties.join(" · "), children);
  }
  const tree = document.createElement("ul");
  tree.className = "plan-tree syntax-tree";
  tree.setAttribute("aria-label", "SQL statement structure");
  tree.append(visit(value, "Statement"));
  ast.replaceChildren(tree);
  astJson.textContent = JSON.stringify(value, null, 2);
}

function showExplanation(value) {
  function createOperator(node) {
    return createTreeNode(node.kind, node.description, (node.inputs || []).map(createOperator));
  }
  plan.replaceChildren(createOperator(value.plan));
  columns.replaceChildren();
  for (const column of value.columns) {
    const row = document.createElement("div");
    const name = document.createElement("strong");
    name.textContent = column.name;
    const type = document.createElement("span");
    type.textContent = `${column.type || "untyped null"} · ${column.nullable ? "nullable" : "required"}`;
    row.append(name, type);
    columns.append(row);
  }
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
  astJson.textContent = "";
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
    if (data.ast) showAst(data.ast);
    if (!response.ok || data.success !== true) {
      if (!data.ast) ast.textContent = "No AST: the statement was not accepted.";
      showError(data.error);
      return;
    }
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
