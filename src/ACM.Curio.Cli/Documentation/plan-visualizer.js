"use strict";

const source = document.querySelector("#plan-source");
const tree = document.querySelector("#visualized-plan");
const status = document.querySelector("#plan-status");
const expand = document.querySelector("#plan-expand");
const collapse = document.querySelector("#plan-collapse");

function clearPlan(message) {
  tree.replaceChildren();
  expand.disabled = collapse.disabled = true;
  source.setAttribute("aria-invalid", "false");
  status.dataset.state = "idle";
  status.textContent = message;
}

function visualize(event) {
  event?.preventDefault();
  clearPlan("Reading plan…");
  try {
    if (source.value.length > 262144) throw new Error("Plan JSON exceeds 262,144 characters.");
    let value;
    try { value = JSON.parse(source.value); }
    catch { throw new Error("Enter valid JSON from Curio --explain or load the example."); }
    const root = value?.explanation?.plan ?? value?.plan ?? value;
    let count = 0;
    function validate(node, depth = 1) {
      if (++count > 512) throw new Error("Plan exceeds 512 operators.");
      if (depth > 64) throw new Error("Plan exceeds 64 levels.");
      if (!node || Array.isArray(node) || typeof node !== "object" ||
          typeof node.kind !== "string" || !node.kind.trim() || node.kind.length > 4096 ||
          typeof node.description !== "string" || node.description.length > 4096 || !Array.isArray(node.inputs)) {
        throw new Error("Each operator needs a nonempty kind, a description (up to 4,096 characters each), and an inputs array. Use Curio query-plan JSON.");
      }
      for (const child of node.inputs) validate(child, depth + 1);
    }
    validate(root);
    function render(node) {
      return createTreeNode(node.kind, node.description, node.inputs.map(render));
    }
    tree.append(render(root));
    expand.disabled = collapse.disabled = !tree.querySelector("details");
    status.dataset.state = "success";
    status.textContent = `${count} ${count === 1 ? "operator" : "operators"}. Inputs appear in plan order. Nothing was executed or uploaded.`;
  } catch (error) {
    clearPlan(error.message);
    source.setAttribute("aria-invalid", "true");
    status.dataset.state = "error";
  }
}

document.querySelector("#plan-form").addEventListener("submit", visualize);
source.addEventListener("input", () => clearPlan("JSON changed. Visualize again to inspect this version."));
source.addEventListener("keydown", event => {
  if ((event.ctrlKey || event.metaKey) && event.key === "Enter") visualize(event);
});
expand.addEventListener("click", () => tree.querySelectorAll("details").forEach(node => { node.open = true; }));
collapse.addEventListener("click", () => tree.querySelectorAll("details").forEach(node => { node.open = false; }));
document.querySelector("#plan-clear").addEventListener("click", () => {
  source.value = "";
  clearPlan("Plan cleared. Paste a plan or load an example.");
  source.focus();
});
document.querySelector("#plan-example").addEventListener("click", () => {
  // Illustrative operator shape, not a bound plan for any user database.
  source.value = JSON.stringify({ plan: {
    kind: "Limit", description: "Illustrative example · first 10 rows", inputs: [{
      kind: "Sort", description: "Blocking · name ASC · stable ties", inputs: [{
        kind: "Project", description: "id, name", inputs: [{
          kind: "TableScan", description: "people · illustrative source", inputs: []
        }]
      }]
    }]
  } }, null, 2);
  visualize();
});
