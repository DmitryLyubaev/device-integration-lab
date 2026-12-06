const SVG_NS = "http://www.w3.org/2000/svg";
const FLOOR_HEIGHT = 60;
// Roughly one lap of the path (period 120), so a fresh replay or gap is never hidden under old laps.
const MAX_POINTS = 110;

export interface Point {
  x: number;
  y: number;
}

export type PointKind = "live" | "replayed";

/** A 100 x 60 m floor in SVG. Readings are drawn as dots joined by short segments. */
export class Plot {
  private readonly layer: SVGGElement;
  private readonly drawn: SVGElement[][] = [];
  private last: Point | null = null;

  constructor(private readonly svg: SVGSVGElement) {
    svg.setAttribute("viewBox", `0 0 100 ${FLOOR_HEIGHT}`);
    this.layer = this.make("g", {});
    svg.appendChild(this.layer);
  }

  drawExpected(points: Point[]): void {
    const expected = this.make("polygon", {
      class: "expected",
      points: points.map((p) => `${p.x},${FLOOR_HEIGHT - p.y}`).join(" "),
    });
    this.svg.insertBefore(expected, this.layer);
  }

  addPoint(point: Point, kind: PointKind): void {
    const parts: SVGElement[] = [];
    if (this.last) parts.push(this.line(this.last, point, `segment ${kind}`));
    parts.push(this.make("circle", { class: `dot ${kind}`, cx: point.x, cy: FLOOR_HEIGHT - point.y, r: 0.55 }));
    parts.forEach((p) => this.layer.appendChild(p));
    this.remember(parts);
    this.last = point;
  }

  /** A dashed, labelled jump for readings that could not be replayed. Never invents points. */
  addGap(to: Point, label: string): void {
    if (!this.last) return;
    const from = this.last;
    const line = this.line(from, to, "gap");
    const text = this.make("text", {
      class: "gap-label",
      x: Math.min(76, Math.max(24, (from.x + to.x) / 2)),
      y: Math.min(FLOOR_HEIGHT - 2, Math.max(4, FLOOR_HEIGHT - (from.y + to.y) / 2 - 2.5)),
    });
    text.textContent = label;
    this.layer.append(line, text);
    this.remember([line, text]);
    this.last = null; // the next point starts a new run; no solid segment across the gap
  }

  clear(): void {
    this.layer.replaceChildren();
    this.drawn.length = 0;
    this.last = null;
  }

  private remember(parts: SVGElement[]): void {
    this.drawn.push(parts);
    while (this.drawn.length > MAX_POINTS) this.drawn.shift()?.forEach((p) => p.remove());
  }

  private line(a: Point, b: Point, cls: string): SVGElement {
    return this.make("line", {
      class: cls,
      x1: a.x,
      y1: FLOOR_HEIGHT - a.y,
      x2: b.x,
      y2: FLOOR_HEIGHT - b.y,
    });
  }

  private make<K extends keyof SVGElementTagNameMap>(tag: K, attrs: Record<string, string | number>): SVGElementTagNameMap[K] {
    const el = document.createElementNS(SVG_NS, tag);
    for (const [k, v] of Object.entries(attrs)) el.setAttribute(k, String(v));
    return el;
  }
}
