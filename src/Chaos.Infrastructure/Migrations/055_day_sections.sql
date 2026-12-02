-- My Day sections. A day's section list (id and name, in order) travels with the day plan and the section a task
-- sits under travels with its day plan item, so every device shows the same groups. A section never touches a task.
ALTER TABLE DayPlans ADD COLUMN SectionsJson TEXT NULL;
ALTER TABLE DayPlanItems ADD COLUMN SectionId TEXT NULL;
