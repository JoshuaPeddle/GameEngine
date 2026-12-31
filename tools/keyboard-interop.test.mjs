import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';

const read = path => readFile(new URL(path, import.meta.url), 'utf8');
const source = await read('../GameEngine.Runner.Avalonia/GameEngine.Runner.Avalonia.Browser/wwwroot/keyboardInterop.js');
const { installKeyboard } = await import('data:text/javascript;base64,' + Buffer.from(source).toString('base64'));

function install(uses = []) {
    globalThis.document = new EventTarget();
    globalThis.window = new EventTarget();
    const calls = [];
    installKeyboard({
        HandleKeyDown: (...given) => { calls.push(['down', ...given]); return uses.includes(given[0]); },
        HandleKeyUp: (...given) => { calls.push(['up', ...given]); },
        ReleaseKeys: () => { calls.push(['release']); }
    });
    const send = (type, key, code, held = {}) => {
        const event = Object.assign(new Event(type, { cancelable: true }), { key, code, shiftKey: false, ctrlKey: false, metaKey: false, ...held });
        document.dispatchEvent(event);
        return event.defaultPrevented;
    };
    return { calls, send };
}

test('new games get the same file', async () => {
    assert.equal(await read('../templates/game/src/GameTemplate.Browser/wwwroot/keyboardInterop.js'), source);
});

test('the browser loses only the keys the game takes, and those that scroll', () => {
    const { send } = install(['Tab']);
    assert.equal(send('keydown', 'Tab', 'Tab'), true);
    assert.equal(send('keydown', 'Escape', 'Escape'), false);
    assert.equal(send('keydown', 'w', 'KeyW', { ctrlKey: true }), false);
    for (const key of ['ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight', ' ']) {
        assert.equal(send('keydown', key, key), true);
        assert.equal(send('keyup', key, key), true);
    }
});

test('the game is told the key, its place and what is held with it', () => {
    const { calls, send } = install();
    send('keydown', '!', 'Digit1', { shiftKey: true });
    send('keyup', 'Control', 'ControlLeft', { metaKey: true });
    assert.deepEqual(calls, [['down', '!', 'Digit1', true, false, false], ['up', 'Control', 'ControlLeft', false, false, true]]);
});

test('leaving the page releases everything', () => {
    const { calls } = install();
    window.dispatchEvent(new Event('blur'));
    assert.deepEqual(calls, [['release']]);
});
