export type Verdict = "apply" | "duplicate" | "gap";

/**
 * Decides what to do with each reading. The browser, not the server, is the authority on what has
 * been applied, so duplicate handling lives here.
 *   - nothing applied yet: apply (it becomes the baseline)
 *   - seq <= last applied: duplicate, discard
 *   - seq == last applied + 1: apply
 *   - anything further ahead: a gap; the reading is applied, the missing range is reported
 */
export class Sequencer {
  lastApplied: number | null = null;

  offer(seq: number): Verdict {
    if (this.lastApplied === null) {
      this.lastApplied = seq;
      return "apply";
    }
    if (seq <= this.lastApplied) return "duplicate";
    const verdict: Verdict = seq === this.lastApplied + 1 ? "apply" : "gap";
    this.lastApplied = seq;
    return verdict;
  }

  reset(): void {
    this.lastApplied = null;
  }
}
