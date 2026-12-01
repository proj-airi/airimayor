import { Icon } from "@iconify/react";
import checkCircleBoldDuotone from "@iconify-icons/solar/check-circle-bold-duotone";
import clockCircleBoldDuotone from "@iconify-icons/solar/clock-circle-bold-duotone";
import playCircleBoldDuotone from "@iconify-icons/solar/play-circle-bold-duotone";
import { Scrollable } from "cs2/ui";
import type { PlanEntry, PlanPriority, PlanStatus } from "./chat-types";
import { useChatText } from "./locale";
import styles from "./chat.module.scss";

const statusIcon = {
  pending: clockCircleBoldDuotone,
  in_progress: playCircleBoldDuotone,
  completed: checkCircleBoldDuotone,
} as const;

const statusClass: Record<PlanStatus, string> = {
  pending: styles.planPending,
  in_progress: styles.planActive,
  completed: styles.planDone,
};

export const PlanStrip = ({ plan }: { plan: PlanEntry[] | null }) => {
  const text = useChatText();
  if (plan == null || plan.length === 0) {
    return (
      <div className={styles.planStrip}>
        <span className={styles.planEmpty}>{text("Plan.None", "No active plan")}</span>
      </div>
    );
  }
  const statusLabel: Record<PlanStatus, string> = {
    pending: text("Plan.Pending", "Pending"),
    in_progress: text("Plan.InProgress", "In progress"),
    completed: text("Plan.Completed", "Completed"),
  };
  const priorityLabel: Record<PlanPriority, string> = {
    high: text("Plan.PriorityHigh", "High priority"),
    medium: text("Plan.PriorityMedium", "Medium priority"),
    low: text("Plan.PriorityLow", "Low priority"),
  };
  return (
    <div className={styles.planStrip}>
      <Scrollable vertical trackVisibility="reserve" className={styles.planList}>
        <div className={styles.planEntries} role="list">
          {plan.map((entry, index) => (
            <div className={styles.planEntry} role="listitem" key={`${index}:${entry.content}`}>
              <span
                className={`${styles.planStatus} ${statusClass[entry.status]}`}
                role="img"
                aria-label={statusLabel[entry.status]}
                title={statusLabel[entry.status]}
              >
                <Icon icon={statusIcon[entry.status]} />
              </span>
              <div className={styles.planContent}>{entry.content}</div>
              <span className={styles.planPriority}>{priorityLabel[entry.priority]}</span>
            </div>
          ))}
        </div>
      </Scrollable>
    </div>
  );
};
