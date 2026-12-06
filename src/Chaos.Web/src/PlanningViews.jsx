import React, { useRef, useState } from "react";
import { Button } from "@/components/ui/button";
import { MarkdownField } from "./MarkdownField.jsx";

export function useSubmissionId() {
  const pending = useRef(new Map());
  const identify = (input) => {
    const signature = JSON.stringify(input);
    if (!pending.current.has(signature)) pending.current.set(signature, crypto.randomUUID());
    return pending.current.get(signature);
  };
  return [identify, (input) => pending.current.delete(JSON.stringify(input))];
}

const dayFormat = new Intl.DateTimeFormat(undefined, { weekday: "long", month: "short", day: "numeric", timeZone: "UTC" });

export function WeekAgenda({ week }) {
  const dates = week.start
    ? Array.from({ length: 7 }, (_, offset) => {
        const date = new Date(week.start + "T00:00:00Z");
        date.setUTCDate(date.getUTCDate() + offset);
        return date;
      })
    : [];

  return (
    <>
      <a className="back" href="#my-day">
        My Day
      </a>
      <div className="screen-heading">
        <h1>My Week</h1>
      </div>
      {dates.length === 0 && <p className="reading-meta">Confirm a week on desktop to see it here.</p>}
      {dates.map((date) => {
        const key = date.toISOString().slice(0, 10);
        const entries = week.entries.filter((entry) => entry.plannedDate === key || entry.dueDate === key);
        return (
          <section className="page-section" key={key} aria-label={dayFormat.format(date)}>
            <h2>{dayFormat.format(date)}</h2>
            {entries.length === 0 ? (
              <p className="reading-meta">No tasks scheduled</p>
            ) : (
              <ul className="rows">
                {entries.map(({ task, plannedDate, dueDate }) => (
                  <li key={task.id}>
                    <a className="list-row" href={`#task/${task.id}?from=%23week`}>
                      <span className="row-title">
                        {task.title}
                        <small>{[plannedDate === key && "Planned", dueDate === key && "Due"].filter(Boolean).join(" · ")}</small>
                      </span>
                    </a>
                  </li>
                ))}
              </ul>
            )}
          </section>
        );
      })}
    </>
  );
}

const delegationStates = ["Pending", "Accepted", "Question", "Declined", "Done", "Closed", "Withdrawn"];

export function TaskConversation({ task, canWrite, send, showReply }) {
  const [idFor, resetId] = useSubmissionId();
  const [markdown, setMarkdown] = useState("");
  const [reason, setReason] = useState("");
  const [declining, setDeclining] = useState(false);
  const [error, setError] = useState("");
  const delegation = task.delegation;

  async function submit(path, body, message) {
    setError("");
    const operation = [path, body];
    const requestId = idFor(operation);
    if (await send(path, { ...body, requestId }, message)) {
      resetId(operation);
      return true;
    }
    setError("Could not confirm the save. Your text is still here.");
    return false;
  }

  async function respond(accept) {
    const path = `/tasks/${task.id}/delegations/${delegation.id}/respond`;
    if (await submit(path, { accept, reason: accept ? null : reason.trim() }, accept ? "Delegation accepted." : "Delegation declined.")) {
      setDeclining(false);
      setReason("");
    }
  }

  return (
    <>
      {delegation && (
        <section className="page-section task-conversation">
          <h2>Delegation</h2>
          <p>{delegationStates[delegation.state]}</p>
          {delegation.message && <p>{delegation.message}</p>}
          {delegation.doneDefinition && (
            <p>
              <strong>Done looks like</strong> {delegation.doneDefinition}
            </p>
          )}
          {delegation.response && <p>{delegation.response}</p>}
          {delegation.canRespond &&
            (declining ? (
              <form
                onSubmit={(event) => {
                  event.preventDefault();
                  void respond(false);
                }}
              >
                <label htmlFor="decline-reason">Reason for declining</label>
                <textarea
                  id="decline-reason"
                  rows={3}
                  maxLength={4000}
                  value={reason}
                  onChange={(event) => setReason(event.target.value)}
                />
                <Button type="submit" disabled={!canWrite || !reason.trim()}>
                  Decline delegation
                </Button>
                <Button type="button" variant="ghost" onClick={() => setDeclining(false)}>
                  Cancel
                </Button>
              </form>
            ) : (
              <div className="task-actions">
                <Button disabled={!canWrite || !task.canChange} onClick={() => void respond(true)}>
                  Accept
                </Button>
                <Button variant="outline" disabled={!canWrite} onClick={() => setDeclining(true)}>
                  Decline
                </Button>
              </div>
            ))}
        </section>
      )}
      {showReply && (
        <form
          className="task-conversation"
          onSubmit={async (event) => {
            event.preventDefault();
            if (await submit(`/tasks/${task.id}/reply`, { markdown: markdown.trim() }, "Update posted.")) setMarkdown("");
          }}
        >
          <label htmlFor="task-update">Write an update</label>
          <MarkdownField id="task-update" label="Write an update" rows={3} maxLength={4000} value={markdown} onChange={setMarkdown} />
          <Button type="submit" disabled={!canWrite || !markdown.trim()}>
            Post update
          </Button>
        </form>
      )}
      {error && (
        <p className="form-error" role="alert">
          {error}
        </p>
      )}
    </>
  );
}
