/**
 * My Day sections: named groups the person sorts one day's tasks under ("Morning", "Deep work").
 * They only exist on the My Day screen and never change a task. The list belongs to the day plan and
 * the section of each task to its day plan item, so both sync; these helpers only shape the lists
 * that are sent to the backend (`myDay.sections`).
 */
export type DaySection = { id: string; name: string };

export const maxSectionName = 60;

const clean = (name: string) => name.trim().slice(0, maxSectionName);

export function addSection(sections: readonly DaySection[], name: string, id: string = crypto.randomUUID()): DaySection[] {
  const trimmed = clean(name);
  return trimmed ? [...sections, { id, name: trimmed }] : [...sections];
}

export function renameSection(sections: readonly DaySection[], id: string, name: string): DaySection[] {
  const trimmed = clean(name);
  return sections.map((section) => (section.id === id && trimmed ? { ...section, name: trimmed } : section));
}

export function removeSection(sections: readonly DaySection[], id: string): DaySection[] {
  return sections.filter((section) => section.id !== id);
}

/** Moves a section one place up (-1) or down (+1). */
export function moveSection(sections: readonly DaySection[], id: string, offset: -1 | 1): DaySection[] {
  const index = sections.findIndex((section) => section.id === id);
  const target = index + offset;
  if (index < 0 || target < 0 || target >= sections.length) return [...sections];
  const next = [...sections];
  [next[index], next[target]] = [next[target], next[index]];
  return next;
}

export type SectionGroup<T> = { section: DaySection | null; rows: T[] };

/**
 * Splits rows (already in day order) into the unsectioned rows first, then one group per section in
 * its own order. Empty sections are kept so a task can be dropped into them.
 */
export function groupBySection<T>(
  sections: readonly DaySection[],
  assignments: Readonly<Record<string, string>>,
  rows: readonly T[],
  taskId: (row: T) => string,
): SectionGroup<T>[] {
  const groups: SectionGroup<T>[] = [{ section: null, rows: [] }, ...sections.map((section) => ({ section, rows: [] as T[] }))];
  const byId = new Map(groups.map((group) => [group.section?.id ?? "", group]));
  for (const row of rows) {
    const sectionId = assignments[taskId(row)];
    byId.get(sectionId && byId.has(sectionId) ? sectionId : "")!.rows.push(row);
  }
  return groups;
}
