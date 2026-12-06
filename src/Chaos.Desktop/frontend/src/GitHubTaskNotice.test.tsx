import { test } from "node:test";
import assert from "node:assert/strict";
import { JSDOM } from "jsdom";
import React from "react";
import { gitHubRpc, type GitHubTaskSyncResponse } from "#neoastra";
const dom = new JSDOM("<!doctype html><html><body></body></html>", { url: "http://localhost" });
Object.defineProperties(globalThis, {
  window: { value: dom.window, configurable: true },
  document: { value: dom.window.document, configurable: true },
  navigator: { value: dom.window.navigator, configurable: true },
  HTMLElement: { value: dom.window.HTMLElement, configurable: true },
});
const { render, screen, waitFor, cleanup, act, fireEvent, within } = await import("@testing-library/react");
const { fakeActivity } = await import("./activityTestApi");
const { configureActivity } = await import("./activity");
const { GitHubTaskNotice } = await import("./GitHubTaskNotice");
const ordinary: GitHubTaskSyncResponse = {
  ok: true,
  connected: false,
  pending: false,
  state: null,
  error: null,
  assignedToMe: null,
  postDiaryByDefault: false,
  linkVersion: null,
  hasConflict: false,
  syncError: null,
  issueUrl: null,
  repository: null,
  dueDateManaged: false,
  syncing: false,
  assignees: null,
  canManage: false,
  pullRequests: null,
  unsentAssignees: null,
  postedAs: null,
  commentsSigned: false,
};

test("ordinary tasks show no GitHub mark and only query local task metadata", async () => {
  const requests: string[] = [];
  const api = {
    ...gitHubRpc,
    taskSync: async ({ taskId }: { taskId: string }) => {
      requests.push(taskId);
      return ordinary;
    },
  };
  render(<GitHubTaskNotice taskId="t1" version="1" revision={0} api={api} />);
  try {
    await waitFor(() => assert.deepEqual(requests, ["t1"]));
    assert.equal(screen.queryByRole("status", { name: "GitHub sync status" }) === null, true);
  } finally {
    cleanup();
  }
});

test("the task view opens the linked GitHub issue and copies its URL", async () => {
  const issueUrl = "https://github.com/example/project/issues/42";
  const opened: string[] = [];
  const copied: string[] = [];
  const api: typeof gitHubRpc = {
    ...gitHubRpc,
    taskSync: async ({ taskId }) => (taskId === "linked" ? { ...ordinary, connected: true, state: "Linked", issueUrl } : ordinary),
  };
  const openApi = {
    openExternal: async ({ url }: { url: string }) => {
      opened.push(url);
      return { ok: true, error: null };
    },
  };
  Object.defineProperty(dom.window.navigator, "clipboard", {
    value: {
      writeText: async (text: string) => {
        copied.push(text);
      },
    },
    configurable: true,
  });
  const view = render(<GitHubTaskNotice taskId="linked" version="1" revision={0} api={api} openApi={openApi} linkOnly />);
  try {
    const link = await screen.findByRole("link", { name: "Open issue on GitHub" });
    assert.equal(link.getAttribute("href"), issueUrl);
    fireEvent.click(link);
    fireEvent.click(screen.getByRole("button", { name: "Copy GitHub issue URL" }));
    await screen.findByText("GitHub issue URL copied.");
    assert.deepEqual(opened, [issueUrl]);
    assert.deepEqual(copied, [issueUrl]);
    assert.equal(screen.queryByRole("status", { name: "GitHub sync status" }), null);

    view.rerender(<GitHubTaskNotice taskId="ordinary" version="1" revision={0} api={api} openApi={openApi} linkOnly />);
    await waitFor(() => assert.equal(screen.queryByRole("link", { name: "Open issue on GitHub" }), null));
  } finally {
    cleanup();
    Reflect.deleteProperty(dom.window.navigator, "clipboard");
  }
});

test("pending changes say not sent and reload after a saved version changes", async () => {
  let response: GitHubTaskSyncResponse = { ...ordinary, connected: true, pending: true, state: "Out of scope" };
  const api = { ...gitHubRpc, taskSync: async () => response };
  const view = render(<GitHubTaskNotice taskId="t1" version="1" revision={0} api={api} />);
  try {
    await screen.findByText("Not sent to GitHub yet.");
    assert.ok(screen.getByText("GitHub · Out of scope"));
    response = { ...response, pending: false, state: "Linked" };
    view.rerender(<GitHubTaskNotice taskId="t1" version="2" revision={0} api={api} />);
    await screen.findByText("GitHub · Linked");
    assert.equal(screen.queryByText("Not sent to GitHub yet.") === null, true);
    assert.ok(screen.getByText(/Sync sends issue changes/));
  } finally {
    cleanup();
  }
});

test("linked pull requests are listed with state and review, and a member sees what is not sent and who signs their comments", async () => {
  const api = {
    ...gitHubRpc,
    taskSync: async () => ({
      ...ordinary,
      connected: true,
      state: "Linked",
      repository: "person/repo",
      postedAs: "person",
      commentsSigned: true,
      canManage: false,
      unsentAssignees: ["Omar"],
      pullRequests: [
        {
          number: "7",
          title: "Fixes #1",
          state: "Merged",
          review: "Approved",
          url: "https://github.com/person/repo/pull/7",
          repository: "person/repo",
        },
        {
          number: "8",
          title: "Follow-up",
          state: "Open",
          review: "None",
          url: "https://github.com/person/repo/pull/8",
          repository: "person/repo",
        },
      ],
    }),
  };
  render(<GitHubTaskNotice taskId="t1" version="1" revision={0} api={api} />);
  try {
    const list = await screen.findByRole("list", { name: "Linked pull requests" });
    assert.ok(within(list).getByRole("button", { name: "person/repo#7 · Merged · Approved" }));
    assert.ok(within(list).getByText("Follow-up"));
    assert.ok(screen.getByText("Not sent to GitHub: Omar has no GitHub login set."));
    assert.ok(screen.getByText(/Comments you post go to GitHub as @person, signed with your name\./));
    assert.equal(screen.queryByRole("button", { name: "Keep as ordinary task" }), null, "only an owner detaches a linked task");
  } finally {
    cleanup();
  }
});

test("a late previous task response cannot mark the newly selected ordinary task", async () => {
  let finish!: (value: GitHubTaskSyncResponse) => void;
  const delayed = new Promise<GitHubTaskSyncResponse>((resolve) => {
    finish = resolve;
  });
  const api = { ...gitHubRpc, taskSync: async ({ taskId }: { taskId: string }) => (taskId === "old" ? delayed : ordinary) };
  const view = render(<GitHubTaskNotice taskId="old" version="1" revision={0} api={api} />);
  try {
    view.rerender(<GitHubTaskNotice taskId="new" version="1" revision={0} api={api} />);
    await act(async () => {
      finish({ ...ordinary, connected: true, pending: true, state: "Linked" });
      await delayed;
    });
    assert.equal(screen.queryByRole("status", { name: "GitHub sync status" }) === null, true);
  } finally {
    cleanup();
  }
});

test("self-assignment queues a local change and updates the task notice", async () => {
  const requests: { taskId: string; assigned: boolean }[] = [];
  const api = {
    ...gitHubRpc,
    taskSync: async () => ({
      ...ordinary,
      connected: true,
      state: "Linked",
      assignedToMe: requests.at(-1)?.assigned ?? false,
      pending: requests.length > 0,
      linkVersion: String(requests.length + 1),
    }),
    setSelfAssignment: async (request: { taskId: string; assigned: boolean }) => {
      requests.push(request);
      return { ok: true, error: null };
    },
  };
  render(<GitHubTaskNotice taskId="t1" version="1" revision={0} api={api} />);
  try {
    fireEvent.click(await screen.findByRole("button", { name: "Assign me" }));
    await screen.findByRole("button", { name: "Unassign me" });
    assert.equal(requests[0].taskId, "t1");
    assert.equal(requests[0].assigned, true);
    assert.ok(screen.getByText("Not sent to GitHub yet."));
  } finally {
    cleanup();
  }
});

test("linked issues show their assignees and the new assignee after Assign me", async () => {
  let assignees = ["octocat"];
  const api = {
    ...gitHubRpc,
    taskSync: async () => ({ ...ordinary, connected: true, state: "Linked", assignedToMe: assignees.includes("person"), assignees }),
    setSelfAssignment: async () => {
      assignees = ["person", ...assignees];
      return { ok: true, error: null };
    },
  };
  render(<GitHubTaskNotice taskId="t1" version="1" revision={0} api={api} />);
  try {
    await screen.findByText("Assigned to octocat");
    fireEvent.click(screen.getByRole("button", { name: "Assign me" }));
    await screen.findByText("Assigned to person, octocat");
  } finally {
    cleanup();
  }
});

test("an issue with no assignees says Unassigned, and unknown assignees show nothing", async () => {
  let response: GitHubTaskSyncResponse = { ...ordinary, connected: true, state: "Linked", assignees: [] };
  const api = { ...gitHubRpc, taskSync: async () => response };
  const view = render(<GitHubTaskNotice taskId="t1" version="1" revision={0} api={api} />);
  try {
    await screen.findByText("Unassigned");
    response = { ...response, assignees: null };
    view.rerender(<GitHubTaskNotice taskId="t1" version="2" revision={0} api={api} />);
    await waitFor(() => assert.equal(screen.queryByText("Unassigned") === null, true));
    assert.equal(screen.queryByText(/Assigned to/) === null, true);
  } finally {
    cleanup();
  }
});

test("conflict dismissal, retry and detach refresh versioned local metadata", async () => {
  let response: GitHubTaskSyncResponse = {
    ...ordinary,
    connected: true,
    state: "Needs attention",
    linkVersion: "7",
    hasConflict: true,
    syncError: "GitHub denied access.",
    canManage: true,
  };
  const requests: { expectedVersion: string; taskId: string }[] = [];
  const api = {
    ...gitHubRpc,
    taskSync: async () => response,
    dismissConflict: async (request: { expectedVersion: string; taskId: string }) => {
      requests.push(request);
      response = { ...response, hasConflict: false, linkVersion: "8" };
      return { ok: true, error: null };
    },
    retryTask: async (request: { expectedVersion: string; taskId: string }) => {
      requests.push(request);
      response = { ...response, syncError: null, state: "Linked", linkVersion: "9" };
      return { ok: true, error: null };
    },
    keepAsOrdinaryTask: async (request: { expectedVersion: string; taskId: string }) => {
      requests.push(request);
      response = { ...response, connected: false };
      return { ok: true, error: null };
    },
  };
  render(<GitHubTaskNotice taskId="t1" version="1" revision={0} api={api} />);
  try {
    fireEvent.click(await screen.findByRole("button", { name: "Dismiss conflict" }));
    await waitFor(() => assert.equal(screen.queryByRole("button", { name: "Dismiss conflict" }) === null, true));
    fireEvent.click(screen.getByRole("button", { name: "Retry" }));
    await screen.findByText("Issue queued for background sync.");
    fireEvent.click(screen.getByRole("button", { name: "Keep as ordinary task" }));
    await waitFor(() => assert.equal(screen.queryByRole("status", { name: "GitHub sync status" }) === null, true));
    assert.deepEqual(
      requests.map((r) => r.expectedVersion),
      ["7", "8", "9"],
    );
    assert.ok(requests.every((r) => r.taskId === "t1"));
  } finally {
    cleanup();
  }
});

test("a failed task action keeps the notice and displays its error", async () => {
  const api = {
    ...gitHubRpc,
    taskSync: async () => ({ ...ordinary, connected: true, state: "Linked", linkVersion: "3", canManage: true }),
    keepAsOrdinaryTask: async () => {
      throw new Error("Reload this task and try again.");
    },
  };
  render(<GitHubTaskNotice taskId="t1" version="1" revision={0} api={api} />);
  try {
    fireEvent.click(await screen.findByRole("button", { name: "Keep as ordinary task" }));
    await screen.findByText("Reload this task and try again.");
    assert.equal(screen.getByRole("button", { name: "Keep as ordinary task" }).hasAttribute("disabled"), false);
  } finally {
    cleanup();
  }
});

test("issue sync refreshes local status and the task when the pushed job state says background work finished", async () => {
  const feed = fakeActivity();
  configureActivity(feed.api);
  let response = { ...ordinary, connected: true, state: "Linked", syncing: true, pending: true };
  let refreshed = 0;
  const api = { ...gitHubRpc, taskSync: async () => response };
  render(
    <GitHubTaskNotice
      taskId="t1"
      version="1"
      revision={0}
      api={api}
      onSynced={() => {
        refreshed++;
      }}
    />,
  );
  try {
    await screen.findByText("Syncing this issue…");
    await waitFor(() => assert.equal(feed.subscribed, true));
    feed.setJobs([{ job: "github.sync", running: true, lastRunId: "r1" }]);
    feed.emit();
    await waitFor(() => assert.equal(feed.calls.jobs >= 2, true));
    response = { ...response, syncing: false, pending: false };
    feed.setJobs([{ job: "github.sync", running: false, lastRunId: "r1", lastOutcome: "ok" }]);
    feed.emit();
    await waitFor(() => assert.equal(refreshed, 1));
    assert.equal(screen.queryByText("Syncing this issue…") === null, true);
    assert.equal(screen.queryByText("Not sent to GitHub yet.") === null, true);
  } finally {
    cleanup();
    configureActivity();
  }
});

test("an issue sync finishing before status is read still refreshes once", async () => {
  let response = { ...ordinary, connected: true, state: "Linked", linkVersion: "1", canManage: true };
  let refreshed = 0,
    reads = 0;
  const api = {
    ...gitHubRpc,
    taskSync: async () => {
      reads++;
      return response;
    },
  };
  const props = {
    taskId: "t1",
    version: "1",
    api,
    onSynced: () => {
      refreshed++;
    },
  };
  const view = render(<GitHubTaskNotice {...props} revision={0} />);
  try {
    await screen.findByRole("button", { name: "Keep as ordinary task" });
    response = { ...response, linkVersion: "2" };
    view.rerender(<GitHubTaskNotice {...props} revision={1} />);
    await waitFor(() => assert.equal(refreshed, 1));
    view.rerender(<GitHubTaskNotice {...props} revision={2} />);
    await waitFor(() => assert.equal(reads, 3));
    assert.equal(refreshed, 1);
  } finally {
    cleanup();
  }
});
