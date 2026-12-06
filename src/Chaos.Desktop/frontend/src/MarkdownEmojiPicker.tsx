import React from "react";
import { gemoji } from "gemoji";
import { Smile } from "lucide-react";
import { Popover } from "radix-ui";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";

const commonNames = new Set([
  "smile",
  "thumbsup",
  "heart",
  "tada",
  "white_check_mark",
  "eyes",
  "rocket",
  "warning",
  "memo",
  "thinking",
  "fire",
  "sparkles",
]);
const suggestions = gemoji.filter(({ names }) => names.some((name) => commonNames.has(name)));

export function MarkdownEmojiPicker({ disabled, onPick }: { disabled?: boolean; onPick: (emoji: string) => void }) {
  const [open, setOpen] = React.useState(false);
  const [query, setQuery] = React.useState("");
  const picked = React.useRef(false);
  const search = query.trim().replace(/^:|:$/g, "").toLowerCase();
  const emoji = search
    ? gemoji
        .filter(
          ({ names, tags, description }) =>
            names.some((name) => name.includes(search)) || tags.some((tag) => tag.includes(search)) || description.includes(search),
        )
        .slice(0, 48)
    : suggestions;

  return (
    <Popover.Root
      open={open}
      onOpenChange={(next) => {
        setOpen(next);
        if (!next) setQuery("");
      }}
    >
      <Popover.Trigger asChild>
        <Button
          type="button"
          variant="ghost"
          size="icon-xs"
          className="text-muted-foreground"
          disabled={disabled}
          aria-label="Insert emoji"
          title="Insert emoji"
        >
          <Smile />
        </Button>
      </Popover.Trigger>
      <Popover.Portal>
        <Popover.Content
          aria-label="Emoji picker"
          align="start"
          sideOffset={4}
          className="z-50 grid w-64 gap-2 rounded-md border bg-popover p-2 text-popover-foreground shadow-lg"
          onCloseAutoFocus={(event) => {
            if (picked.current) event.preventDefault();
            picked.current = false;
          }}
        >
          <Input aria-label="Search emoji" placeholder="Search emoji" value={query} onChange={(event) => setQuery(event.target.value)} />
          {emoji.length > 0 ? (
            <div className="grid max-h-48 grid-cols-6 gap-1 overflow-y-auto">
              {emoji.map(({ emoji, description, names }) => (
                <Button
                  key={emoji}
                  type="button"
                  variant="ghost"
                  size="icon-sm"
                  className="text-base"
                  aria-label={description}
                  title={`:${names[0]}:`}
                  onClick={() => {
                    picked.current = true;
                    setOpen(false);
                    setQuery("");
                    onPick(emoji);
                  }}
                >
                  {emoji}
                </Button>
              ))}
            </div>
          ) : (
            <p role="status" className="px-1 text-sm text-muted-foreground">
              No emoji found.
            </p>
          )}
        </Popover.Content>
      </Popover.Portal>
    </Popover.Root>
  );
}
