import { useLayoutEffect, useRef, useState } from "react";
import type { ChatLine, CityReceiptState, ToolRowState } from "./chat-types";
import { Icon } from "@iconify/react";
import altArrowDownBoldDuotone from "@iconify-icons/solar/alt-arrow-down-bold-duotone";
import { useChatText } from "./locale";
import { jpegPixelSize } from "./jpeg-size";
import { parseMessageClips, splitInlineRuns } from "./clips";
import { framePointedPlace } from "mods/bindings";
import type { PointedPlace } from "./place";
import styles from "./chat.module.scss";

const toolDotClass = (state: ToolRowState): string => {
  switch (state) {
    case "running":
      return styles.dotRunning;
    case "done":
      return styles.dotDone;
    case "error":
      return styles.dotError;
    case "interrupted":
      return styles.dotInterrupted;
  }
};

const inlineRuns = (text: string, key: string) =>
  splitInlineRuns(text).map((run, index) =>
    run.kind === "break" ? (
      <span key={`${key}:${index}`} className={styles.lineBreak} />
    ) : (
      <span key={`${key}:${index}`} className={styles.inlineRun}>
        {run.text}
      </span>
    ),
  );

const roleClass = (kind: ChatLine["kind"]): string => {
  switch (kind) {
    case "user":
      return styles.userRow;
    case "error":
      return styles.errorRow;
    default:
      return styles.assistantRow;
  }
};

// Gameface percentage height follows the content box. A padding ratio box
// leaves that box at 0, so the image lays out 0px tall. Pin a pixel height
// from the frame width and the JPEG ratio.
const ToolImage = ({ src, alt }: { src: string; alt: string }) => {
  const frameRef = useRef<HTMLDivElement>(null);
  const imgRef = useRef<HTMLImageElement>(null);
  const size = jpegPixelSize(src);
  useLayoutEffect(() => {
    const frame = frameRef.current;
    const img = imgRef.current;
    if (!frame || !img) {
      return;
    }
    const apply = () => {
      const width = frame.clientWidth;
      const appliedHeight = size && width > 0 ? Math.round((width * size.height) / size.width) : 0;
      if (appliedHeight > 0 && img.style.height !== `${appliedHeight}px`) {
        img.style.height = `${appliedHeight}px`;
      }
    };
    apply();
    let observer: ResizeObserver | null = null;
    if (typeof ResizeObserver === "function") {
      observer = new ResizeObserver(apply);
      observer.observe(frame);
    }
    return () => observer?.disconnect();
  }, [src, size?.width, size?.height]);
  return (
    <div ref={frameRef} className={styles.toolImageFrame}>
      <img ref={imgRef} className={styles.toolImage} src={src} alt={alt} />
    </div>
  );
};

const ToolRow = ({ line }: { line: Extract<ChatLine, { kind: "tool" }> }) => {
  const [expanded, setExpanded] = useState(false);
  const text = useChatText();
  const stateLabel: Record<ToolRowState, string> = {
    running: text("Tool.Running", "Running"),
    done: text("Tool.Done", "Done"),
    error: text("Tool.Error", "Error"),
    interrupted: text("Tool.Interrupted", "Interrupted"),
  };
  return (
    <div className={styles.toolRow}>
      <div
        className={styles.toolHeader}
        onClick={() => setExpanded(!expanded)}
      >
        <span className={`${styles.toolDot} ${toolDotClass(line.state)}`} />
        <span className={styles.toolName}>{line.name}</span>
        <span className={styles.toolState}>{stateLabel[line.state]}</span>
        <span
          className={styles.toolChevron}
          style={{
            transform: expanded ? "none" : "rotate(-90deg)",
          }}
        >
          <Icon icon={altArrowDownBoldDuotone} />
        </span>
      </div>
      {expanded ? (
        <div className={styles.toolBody}>
          {line.args ? (
            <>
              <div className={styles.toolSectionLabel}>{text("Tool.Arguments", "Arguments")}</div>
              <pre className={styles.toolPre}>{line.args}</pre>
            </>
          ) : null}
          <div className={styles.toolSectionLabel}>{text("Tool.Result", "Result")}</div>
          {line.image ? (
            <ToolImage src={line.image} alt={line.name} />
          ) : null}
          <pre className={styles.toolPre}>{line.result ?? text("Tool.NoResult", "No result yet.")}</pre>
        </div>
      ) : null}
    </div>
  );
};

const receiptAppearance: Record<CityReceiptState, { key: string; label: string; dot: string }> = {
  pending: { key: "Receipt.Pending", label: "Checking", dot: styles.dotRunning },
  applied: { key: "Receipt.Applied", label: "Applied", dot: styles.dotDone },
  rejected: { key: "Receipt.Rejected", label: "Rejected", dot: styles.dotError },
  partial: { key: "Receipt.Partial", label: "Review needed", dot: styles.dotError },
};

const CityReceiptRow = ({ line }: { line: Extract<ChatLine, { kind: "city_receipt" }> }) => {
  const text = useChatText();
  const appearance = receiptAppearance[line.state];
  const background = line.state === "rejected" || line.state === "partial"
    ? styles.errorRow
    : styles.assistantRow;
  return (
    <div className={`${styles.messageRow} ${background}`} role="status">
      <div className={styles.receiptHeader}>
        <span className={`${styles.toolDot} ${appearance.dot}`} />
        <span className={styles.roleLabel}>{text("Receipt.Title", "City map")}</span>
        <span className={styles.toolState}>{text(appearance.key, appearance.label)}</span>
      </div>
      {line.text ? (
        <span className={`${styles.messageText} ${styles.messageFlow}`}>
          {inlineRuns(line.text, "receipt")}
        </span>
      ) : null}
    </div>
  );
};

export const MessageRow = ({ line }: { line: ChatLine }) => {
  const text = useChatText();
  if (line.kind === "tool") {
    return <ToolRow line={line} />;
  }
  if (line.kind === "city_receipt") {
    return <CityReceiptRow line={line} />;
  }
  const roleName =
    line.kind === "user"
      ? text("Role.You", "You")
      : line.kind === "error"
        ? text("Role.Error", "Error")
        : text("Role.Mayor", "AIRI");
  const frame = (place: PointedPlace) => {
    framePointedPlace(JSON.stringify(place));
  };
  return (
    <div className={`${styles.messageRow} ${roleClass(line.kind)}`}>
      <span className={styles.roleLabel}>{roleName}</span>
      {line.kind === "user" && line.places.length > 0 ? (
        <span className={styles.historyPlaces}>
          {line.places.map((place) => (
            <span
              key={place.id}
              role="button"
              className={styles.clipInline}
              onClick={() => frame(place)}
            >
              {place.name}
            </span>
          ))}
        </span>
      ) : null}
      {line.kind === "user" && line.text.length > 0 ? (
        <span className={styles.messageText}>{line.text}</span>
      ) : null}
      {line.kind !== "user" ? (
        <span className={`${styles.messageText} ${styles.messageFlow}`}>
          {parseMessageClips(line.text).map((segment, index) =>
            segment.kind === "text" ? (
              inlineRuns(segment.text, String(index))
            ) : (
              <span
                key={segment.place.id}
                role="button"
                className={styles.clipInline}
                onClick={() => frame(segment.place)}
              >
                {segment.place.name}
              </span>
            ),
          )}
          {line.kind === "assistant" && line.streaming ? (
            <span className={styles.inlineRun}>…</span>
          ) : null}
        </span>
      ) : null}
    </div>
  );
};
