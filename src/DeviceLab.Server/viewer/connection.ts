import type { ResumeMessage, ServerMessage } from "./protocol.js";

/** Delays before each reconnect attempt after an unplanned drop. */
export const BACKOFF_MS = [500, 1000, 2000, 4000];
export const DEMO_DROP_CODE = 4000;

export type Hold = number | "manual";

export interface ConnectionEvents {
  connecting(): void;
  message(message: ServerMessage): void;
  /** planned: closed by the demo Drop control rather than by the network or server. */
  closed(planned: boolean): void;
}

/** Owns the WebSocket: sends the resume frame on open and reconnects after drops. */
export class FeedConnection {
  private socket: WebSocket | null = null;
  private retryTimer: number | undefined;
  private attempt = 0;
  private plannedHold: Hold | null = null;

  constructor(
    private readonly url: string,
    private readonly resume: () => ResumeMessage,
    private readonly events: ConnectionEvents,
  ) {}

  connect(): void {
    window.clearTimeout(this.retryTimer);
    this.events.connecting();
    const socket = new WebSocket(this.url);
    this.socket = socket;
    socket.onopen = () => socket.send(JSON.stringify(this.resume()));
    socket.onmessage = (e) => {
      const message = JSON.parse(e.data as string) as ServerMessage;
      if (message.type === "hello") this.attempt = 0;
      this.events.message(message);
    };
    socket.onclose = () => this.onClose(socket);
  }

  /** Demo control: close now and stay away for `hold` ms, or until reconnectNow() when "manual". */
  drop(hold: Hold): void {
    if (!this.socket || this.socket.readyState !== WebSocket.OPEN) return;
    this.plannedHold = hold;
    this.socket.close(DEMO_DROP_CODE, "demo drop");
  }

  reconnectNow(): void {
    if (this.socket) return; // already connected or connecting
    this.connect();
  }

  private onClose(socket: WebSocket): void {
    if (socket !== this.socket) return;
    this.socket = null;
    const planned = this.plannedHold !== null;
    const hold = this.plannedHold;
    this.plannedHold = null;
    this.events.closed(planned);

    if (planned) {
      if (hold !== "manual") this.retryTimer = window.setTimeout(() => this.connect(), hold ?? 0);
      return;
    }
    const delay = BACKOFF_MS[Math.min(this.attempt, BACKOFF_MS.length - 1)];
    this.attempt++;
    this.retryTimer = window.setTimeout(() => this.connect(), delay);
  }
}
