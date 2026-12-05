import React from "react";
import { CalendarDays, ChevronLeft, ChevronRight, Flag, Video } from "lucide-react";

const heading = new Intl.DateTimeFormat(undefined, { weekday: "long", month: "short", day: "numeric", timeZone: "UTC" });
const range = new Intl.DateTimeFormat(undefined, { month: "short", day: "numeric", year: "numeric", timeZone: "UTC" });
const timestamp = new Intl.DateTimeFormat(undefined, { dateStyle: "medium", timeStyle: "short" });
const localDay = (date) => new Date(date + "T00:00:00Z");

export function calendarHref(start, space) {
  const params = new URLSearchParams();
  if (start) params.set("start", start);
  if (space) params.set("space", space);
  return params.size ? `#calendar?${params}` : "#calendar";
}

export function CalendarAgenda({ agenda, spaces, selectedSpace }) {
  const names = new Map(spaces.map((space) => [space.id, space.name]));
  const back = calendarHref(agenda.start, selectedSpace);
  return (
    <>
      <a className="back" href="#my-day">
        <ChevronLeft size={18} /> My Day
      </a>
      <div className="screen-heading">
        <h1>Calendar</h1>
      </div>
      <p className="calendar-range">{range.formatRange(localDay(agenda.start), localDay(agenda.days.at(-1).date))}</p>
      <div className="calendar-controls">
        <nav aria-label="Calendar dates">
          {agenda.previous && (
            <a className="calendar-link" href={calendarHref(agenda.previous, selectedSpace)} aria-label="Previous 14 days">
              <ChevronLeft size={18} />
            </a>
          )}
          <a className="calendar-link" href={calendarHref(null, selectedSpace)}>
            Today
          </a>
          {agenda.next && (
            <a className="calendar-link" href={calendarHref(agenda.next, selectedSpace)} aria-label="Next 14 days">
              <ChevronRight size={18} />
            </a>
          )}
        </nav>
        <label className="calendar-space">
          Space
          <select
            value={selectedSpace ?? ""}
            onChange={(event) => {
              window.location.hash = calendarHref(agenda.start, event.target.value);
            }}
          >
            <option value="">All spaces</option>
            {spaces.map((space) => (
              <option key={space.id} value={space.id}>
                {space.name}
              </option>
            ))}
          </select>
        </label>
      </div>
      {agenda.meetingsPending && <p className="reading-meta">Some calendars are waiting to sync from desktop.</p>}
      {agenda.meetingsStale && (
        <p className="reading-meta">Some meeting data may be out of date. Oldest sync {timestamp.format(new Date(agenda.meetingsAsOf))}.</p>
      )}
      {agenda.days.map((day) => {
        const rows = [
          ...day.entries.map((entry) => ({ entry, time: entry.time?.slice(0, 5) ?? "" })),
          ...day.meetings.map((meeting) => ({ meeting, time: meeting.allDay ? "" : meeting.start })),
        ].sort((left, right) => left.time.localeCompare(right.time));
        return (
          <section className="page-section calendar-day" key={day.date} aria-labelledby={`calendar-day-${day.date}`}>
            <h2 id={`calendar-day-${day.date}`}>
              <time dateTime={day.date}>{heading.format(localDay(day.date))}</time>
              {day.date === agenda.today && <span>Today</span>}
            </h2>
            {rows.length === 0 ? (
              <p className="reading-meta">Nothing scheduled</p>
            ) : (
              <ul className="rows">
                {rows.map(({ entry, meeting, time }) =>
                  entry ? (
                    <li key={`${entry.kind}:${entry.taskId}`}>
                      <a className="list-row" href={`#task/${entry.taskId}?from=${encodeURIComponent(back)}`}>
                        <span className="list-icon">{entry.kind === "due" ? <Flag /> : <CalendarDays />}</span>
                        <span className="row-title">
                          {entry.title}
                          <small>
                            {[
                              entry.kind === "due" ? "Due" : "Planned",
                              time,
                              entry.estimateMinutes != null && `${entry.estimateMinutes} min`,
                              !selectedSpace && names.get(entry.spaceId),
                            ]
                              .filter(Boolean)
                              .join(" · ")}
                          </small>
                        </span>
                      </a>
                    </li>
                  ) : (
                    <AgendaMeeting key={`meeting:${meeting.id}`} meeting={meeting} />
                  ),
                )}
              </ul>
            )}
          </section>
        );
      })}
    </>
  );
}

function AgendaMeeting({ meeting }) {
  const video = meeting.videoUrl?.startsWith("https://") ? meeting.videoUrl : null;
  const url = video ?? (meeting.webUrl?.startsWith("https://") ? meeting.webUrl : null);
  const time = meeting.allDay ? "All day" : `${meeting.start}–${meeting.end}`;
  return (
    <li>
      <div className="list-row calendar-meeting">
        <span className="list-icon" style={{ color: meeting.color ?? undefined }}>
          <Video />
        </span>
        <span className="row-title">
          {meeting.title}
          <small>
            Meeting · {time}
            {!meeting.busy && " · Free"}
          </small>
        </span>
        {url && (
          <a
            className="calendar-link"
            href={url}
            target="_blank"
            rel="noopener noreferrer"
            aria-label={`${video ? "Join" : "Open"} ${meeting.title}`}
          >
            {video ? "Join" : "Open"}
          </a>
        )}
      </div>
    </li>
  );
}
