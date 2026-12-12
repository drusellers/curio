"use strict";

function createTreeNode(title, description, children = []) {
  const item = document.createElement("li");
  const card = document.createElement(children.length ? "details" : "div");
  card.className = "plan-operator";
  const label = document.createElement(children.length ? "summary" : "div");
  label.className = "plan-label";
  const kind = document.createElement("span");
  kind.className = "plan-kind";
  kind.textContent = title;
  label.append(kind);
  if (description) {
    const detail = document.createElement("span");
    detail.className = "plan-description";
    detail.textContent = description;
    label.append(detail);
  }
  card.append(label);
  if (children.length) {
    card.open = true;
    const list = document.createElement("ul");
    list.append(...children);
    card.append(list);
  }
  item.append(card);
  return item;
}

