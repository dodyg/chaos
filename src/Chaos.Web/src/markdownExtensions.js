import { splitMarkdownAlert } from "../../Chaos.Desktop/frontend/src/markdownAlerts";
import { checklistStateOffset } from "../../Chaos.Desktop/frontend/src/markdownEditing";
import { renderEmojiText } from "../../Chaos.Desktop/frontend/src/markdownEmoji";

function visit(node, transform) {
  transform(node);
  node.children?.forEach((child) => visit(child, transform));
}

export function remarkMarkdownExtensions() {
  return (tree, file) => {
    const source = String(file);
    for (const block of tree.children) {
      const alert = splitMarkdownAlert(block, source);
      if (alert) {
        block.children = alert.blocks;
        block.data = { hName: "aside", hProperties: { dataMarkdownAlert: alert.type } };
      }
    }
    visit(tree, (node) => {
      if (node.type === "text") node.value = renderEmojiText(node.value);
      if (node.type !== "listItem" || typeof node.checked !== "boolean") return;
      const paragraph = node.children[0];
      const start = node.position?.start.offset;
      const content = paragraph?.children?.[0]?.position?.start.offset ?? paragraph?.position?.start.offset;
      if (start === undefined || content === undefined) return;
      const offset = checklistStateOffset(source, start, content);
      if (offset !== null) node.data = { hProperties: { dataChecklistOffset: offset } };
    });
  };
}

function checklistText(node) {
  if (node.tagName === "ul" || node.tagName === "ol") return "";
  return node.value ?? node.children?.map(checklistText).join("") ?? "";
}

export function rehypeMarkdownChecklist() {
  return (tree) => {
    visit(tree, (node) => {
      if (node.tagName !== "li" || !node.properties.className?.includes("task-list-item")) return;
      const first = node.children.find((child) => child.type === "element");
      const checkbox = first?.tagName === "p" ? first.children[0] : first;
      if (checkbox?.tagName !== "input" || checkbox.properties.type !== "checkbox") return;

      checkbox.properties.dataChecklistOffset = node.properties.dataChecklistOffset;
      checkbox.properties.dataChecklistLabel = checklistText(node).trim();
      delete node.properties.dataChecklistOffset;
      if (!checkbox.properties.checked) return;

      const completed = { className: ["checklist-completed"] };
      node.children = node.children.map((child) => {
        if (child === checkbox || child.tagName === "ul" || child.tagName === "ol") return child;
        if (child.type === "element") {
          child.properties.className = [...(child.properties.className ?? []), "checklist-completed"];
          return child;
        }
        if (!child.value?.trim()) return child;
        return { type: "element", tagName: "span", properties: completed, children: [child] };
      });
    });
  };
}
