import { motion, play, setMotion } from "../shared/motion.js";
import { node } from "../shared/dom.js";
import { motionLevels, type MotionLevel } from "../state/preferences.js";

const current = new WeakMap<HTMLElement, HTMLButtonElement>();
const slides = new WeakMap<HTMLElement, HTMLElement>();

export function press(button: HTMLButtonElement, selected: boolean) {
    button.setAttribute("aria-pressed", String(selected));
    const group = button.parentElement;
    if (!selected || !group) return;
    const previous = current.get(group);
    current.set(group, button);
    if (!previous || previous === button || motion() === "off" || !button.offsetWidth || !previous.offsetWidth) return;

    const moving = slides.get(group);
    const start = (moving ?? previous).getBoundingClientRect();
    const end = button.getBoundingClientRect();
    moving?.remove();
    const slide = node("span", "segment-slide");
    slide.style.left = button.offsetLeft + "px";
    slide.style.top = button.offsetTop + "px";
    slide.style.width = end.width + "px";
    slide.style.height = end.height + "px";
    group.classList.add("sliding");
    group.append(slide);
    slides.set(group, slide);
    play(slide, [
        { transform: "translateX(" + (start.left - end.left) + "px) scaleX(" + start.width / end.width + ")" },
        { transform: "none" }
    ], 210, () => {
        slide.remove();
        if (slides.get(group) !== slide) return;
        slides.delete(group);
        group.classList.remove("sliding");
    });
}

export function bindMotion(initial: MotionLevel, save: (level: MotionLevel) => void) {
    let selected = initial;
    const buttons = document.querySelectorAll<HTMLButtonElement>("[data-motion]");
    function select(level: MotionLevel) {
        setMotion(level);
        for (const button of buttons) press(button, button.dataset.motion === level);
    }
    for (const button of buttons) {
        const level = motionLevels.find(value => value === button.dataset.motion);
        if (!level) throw new Error("Неизвестный режим анимации");
        button.onclick = () => {
            if (selected === level) return;
            selected = level;
            select(level);
            save(level);
        };
    }
    select(initial);
}
