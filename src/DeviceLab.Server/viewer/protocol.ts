// Frames on /feed. Mirrors src/DeviceLab.Server/Feed/Messages.cs (camelCase, "type" discriminator).

export interface Reading {
  type: "reading";
  deviceId: string;
  seq: number;
  x: number;
  y: number;
  t: string;
}

export type ServerMessage =
  | { type: "hello"; streamId: string; oldestSeq: number; latestSeq: number }
  | { type: "reset"; streamId: string }
  | { type: "replay"; fromSeq: number; toSeq: number }
  | Reading
  | { type: "live"; afterSeq: number }
  | { type: "gap"; missingFrom: number; missingTo: number };

export interface ResumeMessage {
  type: "resume";
  deviceId: string;
  streamId: string | null;
  lastSeq: number | null;
}

export interface DemoConfig {
  deviceId: string;
  mode: "Timer" | "Manual";
  ratePerSecond: number;
  replayWindow: number;
}

export interface PathPoint {
  seq: number;
  x: number;
  y: number;
}
