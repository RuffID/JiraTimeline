import type { MotionLevel } from "../state/preferences.js";

let level: MotionLevel = "off";
let query: MediaQueryList | undefined;
const running = new Map<Element, Animation>();
type DrawFrame = (progress: number, elapsed: number) => void;
const frames = new Map<Element, { id: number; draw: DrawFrame }>();

export function motion() { return level; }

export function setMotion(preference: MotionLevel) {
    if (query) query.onchange = null;
    const reduced = query = window.matchMedia("(prefers-reduced-motion: reduce)");
    function update() {
        const next = reduced.matches ? "off" : preference;
        document.body.classList.toggle("motion-on", next !== "off");
        document.body.classList.toggle("motion-full", next === "full");
        document.body.classList.toggle("motion-off", next === "off");
        if (next === level) return;
        level = next;
        for (const effect of running.values()) effect.cancel();
        running.clear();
        for (const frame of frames.values()) {
            window.cancelAnimationFrame(frame.id);
            frame.draw(1, 1);
        }
        frames.clear();
    }
    reduced.onchange = update;
    update();
}

/** Один эффект на элемент. При отмене временные слои тоже нужно убрать. */
export function play(target: Element, keys: Keyframe[], duration: number, done?: () => void) {
    running.get(target)?.cancel();
    if (level === "off") {
        done?.();
        return;
    }
    const effect = target.animate(keys, { duration, easing: "cubic-bezier(.2,.72,.24,1)" });
    running.set(target, effect);
    effect.oncancel = effect.onfinish = () => {
        if (running.get(target) === effect) running.delete(target);
        done?.();
    };
}

export function stopFrames(target: Element) {
    const frame = frames.get(target);
    if (!frame) return;
    window.cancelAnimationFrame(frame.id);
    frames.delete(target);
}

/** При смене цели прежний расчёт прекращается без скачка к старому итогу. */
export function tween(target: Element, duration: number, draw: DrawFrame) {
    stopFrames(target);
    if (level !== "full") {
        draw(1, 1);
        return;
    }
    const start = performance.now();
    const frame = { id: 0, draw };
    function tick(now: number) {
        const t = Math.min(1, Math.max(0, (now - start) / duration));
        draw(1 - (1 - t) ** 3, t);
        if (t < 1) frame.id = window.requestAnimationFrame(tick);
        else frames.delete(target);
    }
    frames.set(target, frame);
    tick(start);
}

const counts = new WeakMap<Element, number>();
export function countTo(target: HTMLElement, value: number, format: (value: number) => string = String) {
    const from = counts.get(target) ?? 0;
    const label = format(value);
    target.setAttribute("aria-label", label);
    if (from === value) {
        stopFrames(target);
        target.textContent = label;
        return;
    }
    tween(target, 350, progress => {
        const current = progress === 1 ? value : Math.round(from + (value - from) * progress);
        counts.set(target, current);
        const text = format(current);
        if (text !== target.textContent) target.textContent = text;
    });
}
