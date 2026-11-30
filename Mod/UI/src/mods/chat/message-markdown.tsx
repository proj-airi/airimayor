import { Fragment, useMemo, type CSSProperties, type ReactNode } from "react";
import { Scrollable } from "cs2/ui";
import MarkdownIt from "markdown-it";
import { framePointedPlace, openChatLink } from "mods/bindings";
import { readMessageClip } from "./clips";
import type { PointedPlace } from "./place";
import styles from "./chat.module.scss";

type Token = MarkdownIt.Token;

const markdown = new MarkdownIt({ html: false, linkify: true });
markdown.linkify.set({ fuzzyLink: true, fuzzyEmail: false });
markdown.validateLink = (url: string) => /^https?:\/\//i.test(url);

markdown.inline.ruler.before("autolink", "pointed_place", (state, silent) => {
  if (state.src[state.pos] !== "<" || state.linkLevel > 0) {
    return false;
  }
  const clip = readMessageClip(state.src, state.pos, state.posMax);
  if (!clip) {
    return false;
  }
  if (!silent) {
    if (clip.place) {
      state.push("pointed_place", "", 0).meta = { place: clip.place };
    } else {
      state.pending += state.src.slice(state.pos, clip.end);
    }
  }
  state.pos = clip.end;
  return true;
});

markdown.core.ruler.before("inline", "task_marker", ({ tokens }) => {
  for (let index = 2; index < tokens.length; index++) {
    const inline = tokens[index];
    const item = tokens[index - 2];
    if (item.type !== "list_item_open" || tokens[index - 1].type !== "paragraph_open" || inline.type !== "inline") {
      continue;
    }
    const marker = /^\[([ \txX])\](?:[ \t\n]+|$)/.exec(inline.content);
    if (marker) {
      item.attrSet("data-task-checked", String(marker[1].toLowerCase() === "x"));
      inline.content = inline.content.slice(marker[0].length);
    }
  }
});

const tokenText = (token: Token, attribute: string) => {
  const value = token.attrGet(attribute);
  return typeof value === "string" ? value : undefined;
};

const externalLink = (href: string, title: string | undefined, content: ReactNode, key: number) => (
  <a
    key={key}
    className={styles.markdownLink}
    href={href}
    title={title}
    onClick={(event) => {
      event.preventDefault();
      openChatLink(href);
    }}
  >
    {content}
  </a>
);

const renderMarker = (checked: string | undefined, number: number | null) => {
  if (checked !== undefined) {
    return (
      <span
        className={styles.markdownCheckbox}
        role="checkbox"
        aria-checked={checked === "true"}
        aria-disabled="true"
      >
        {checked === "true" ? "✓" : ""}
      </span>
    );
  }
  return <span className={styles.markdownMarker} aria-hidden="true">{number === null ? "•" : number + "."}</span>;
};

const renderContainer = (token: Token, children: ReactNode[], key: number, number: number | null) => {
  switch (token.type) {
    case "paragraph_open":
      return <p key={key} cohinline="" className={styles.markdownParagraph}>{children}</p>;
    case "heading_open":
      return (
        <p key={key} cohinline="" className={styles.markdownHeading} role="heading" aria-level={Number(token.tag[1])}>
          {children}
        </p>
      );
    case "strong_open":
      return <strong key={key}>{children}</strong>;
    case "em_open":
      return <i key={key}>{children}</i>;
    case "s_open":
      return <span key={key} className={styles.markdownStrike}>{children}</span>;
    case "link_open":
      return externalLink(tokenText(token, "href") ?? "", tokenText(token, "title"), children, key);
    case "blockquote_open":
      return <div key={key} className={styles.markdownQuote}>{children}</div>;
    case "bullet_list_open":
    case "ordered_list_open":
      return <div key={key} role="list" className={styles.markdownList}>{children}</div>;
    case "list_item_open":
      return (
        <div key={key} role="listitem" className={styles.markdownItem}>
          {renderMarker(tokenText(token, "data-task-checked"), number)}
          <div className={styles.markdownItemBody}>{children}</div>
        </div>
      );
    case "table_open":
      return (
        <Scrollable key={key} horizontal vertical={false} className={styles.markdownTableViewport}>
          <div role="table" className={styles.markdownTable}>{children}</div>
        </Scrollable>
      );
    case "thead_open":
    case "tbody_open":
      return <div key={key} role="rowgroup" className={styles.markdownTable}>{children}</div>;
    case "tr_open":
      return <div key={key} role="row" className={styles.markdownTableRow}>{children}</div>;
    case "th_open":
    case "td_open": {
      const align = tokenText(token, "style")?.split(":")[1] as CSSProperties["textAlign"];
      return (
        <div key={key} role={token.tag === "th" ? "columnheader" : "cell"} className={styles.markdownCell}>
          <p cohinline="" className={styles.markdownParagraph} style={{ textAlign: align }}>{children}</p>
        </div>
      );
    }
    default:
      return <Fragment key={key}>{children}</Fragment>;
  }
};

const renderLeaf = (token: Token, key: number, inLink: boolean): ReactNode => {
  switch (token.type) {
    case "inline":
      return <Fragment key={key}>{renderTokens(token.children ?? [])}</Fragment>;
    case "text":
      return token.content;
    case "softbreak":
    case "hardbreak":
      return <br key={key} />;
    case "code_inline":
      return <span key={key} className={styles.markdownInlineCode}>{token.content}</span>;
    case "fence":
    case "code_block":
      return <div key={key} className={styles.markdownCodeBlock}>{token.content.replace(/\n$/, "")}</div>;
    case "hr":
      return <div key={key} role="separator" className={styles.markdownRule} />;
    case "image": {
      const href = tokenText(token, "src") ?? "";
      const label = markdown.renderer.renderInlineAsText(token.children ?? [], markdown.options, {}) || href;
      return inLink ? label : externalLink(href, tokenText(token, "title"), label, key);
    }
    case "pointed_place": {
      const place = token.meta?.place as PointedPlace;
      return (
        <span
          key={key}
          role="button"
          className={styles.markdownPlace}
          onClick={() => framePointedPlace(JSON.stringify(place))}
        >
          {place.name}
        </span>
      );
    }
    default:
      return token.content;
  }
};

const renderTokens = (tokens: Token[]): ReactNode[] => {
  let cursor = 0;
  const read = (parent?: Token, inLink = false): ReactNode[] => {
    const children: ReactNode[] = [];
    let nextNumber = Number(parent?.attrGet("start") ?? 1);
    while (cursor < tokens.length) {
      const key = cursor;
      const token = tokens[cursor++];
      if (token.nesting < 0) {
        break;
      }
      if (token.nesting > 0) {
        const number = token.type === "list_item_open" && parent?.tag === "ol" ? nextNumber++ : null;
        children.push(renderContainer(token, read(token, inLink || token.type === "link_open"), key, number));
      } else {
        children.push(renderLeaf(token, key, inLink));
      }
    }
    return children;
  };
  return read();
};

export const MessageMarkdown = ({ text, streaming }: { text: string; streaming: boolean }) => {
  const content = useMemo(() => renderTokens(markdown.parse(text, {})), [text]);
  return (
    <div className={styles.markdown}>
      {content}
      {streaming ? <span aria-hidden="true">…</span> : null}
    </div>
  );
};
