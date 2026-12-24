import test from "node:test";
import assert from "node:assert/strict";
import { installDom, replaceGlobal } from "./dom.mts";
import { directory } from "../../artifacts/frontend/state/catalog.js";
import { bindChoices, choiceOption, refreshChoices } from "../../artifacts/frontend/ui/choices.js";
import { avatar, personLabel } from "../../artifacts/frontend/ui/identity.js";

test("фильтры автора и исполнителя запрашивают только доступные по адресу аватары", t => {
    const { document, field } = installDom(t);
    replaceGlobal(t, "innerHeight", 600);
    replaceGlobal(t, "innerWidth", 900);
    replaceGlobal(t, "HTMLElement", class { showPopover() {} });
    const participants = [
        { id: "a", name: "Анна Иванова", assigned: 1, logs: 1, hasAvatar: false },
        { id: "b", name: "Борис Петров", assigned: 1, logs: 1, hasAvatar: true }
    ];
    const report = { issues: [], projects: [], index: { participants, labels: [], entries: 2, unassigned: true } };
    const { choices } = directory(report);
    const selects = ["author", "assignee"].map(key => {
        const select = field(key);
        select.id = select.name = key;
        select.replaceChildren(new Option("Все", ""), ...choices[key].map(choiceOption));
        select.selectedOptions = [select.options.find(item => item.value === "a")];
        select.after = (trigger, popup) => { select.trigger = trigger; select.popup = popup; };
        return select;
    });
    t.mock.method(document, "querySelectorAll", () => selects);
    bindChoices();
    refreshChoices();

    for (const { trigger, popup } of selects) {
        assert.equal(trigger.children[0].textContent, "АИ");
        assert.equal(trigger.querySelectorAll("img").length, 0);
        const [, search, list] = popup.children;
        popup.matches = () => true;
        list.querySelector = () => null;
        popup.dispatchEvent(new Event("toggle"));
        const [photo] = list.querySelectorAll("img");
        assert.deepEqual(list.querySelectorAll("img").map(img => img.src), ["?handler=Avatar&id=b"]);
        const replace = t.mock.method(list, "replaceChildren");
        popup.dispatchEvent(new Event("toggle"));
        assert.equal(replace.mock.callCount(), 0);
        assert.equal(list.querySelectorAll("img")[0], photo);
        search.value = "анна";
        search.oninput();
        assert.equal(list.children.length, 1);
        assert.equal(list.children[0].children[0].textContent, "АИ");
        assert.equal(list.querySelectorAll("img").length, 0);
        search.value = "";
        search.oninput();
        assert.equal(list.querySelectorAll("img")[0], photo);
    }

    participants[0].hasAvatar = true;
    const updated = directory(report);
    for (const select of selects) {
        select.replaceChildren(...updated.choices[select.id].map(choiceOption));
        select.selectedOptions = [select.options.find(item => item.value === "a")];
    }
    refreshChoices();
    for (const { trigger } of selects) {
        assert.equal(trigger.querySelectorAll("img")[0].src, "?handler=Avatar&id=a");
    }
});

test("заглушка и ошибка сохраняют инициалы, настоящее фото показывается", t => {
    installDom(t);
    for (const kind of ["placeholder", "error", "photo"]) {
        const face = avatar("u", "Анна Иванова");
        const [image] = face.querySelectorAll("img");
        image.naturalWidth = image.naturalHeight = kind === "photo" ? 48 : 1;
        if (kind === "error") image.onerror();
        else image.onload();
        if (kind === "photo") {
            assert.equal(image.classList.contains("loaded"), true);
            assert.equal(face.querySelectorAll("img").length, 1);
        } else {
            assert.equal(face.querySelectorAll("img").length, 0);
            assert.equal(face.textContent, "АИ");
        }
    }
});

test("в подписи участника без фото остаётся только имя", t => {
    installDom(t);
    const label = personLabel("u", "Анна Иванова");
    const [image] = label.querySelectorAll("img");
    image.naturalWidth = image.naturalHeight = 1;
    image.onload();
    assert.equal(label.childElementCount, 1);
    assert.equal(label.textContent, "Анна Иванова");
});
