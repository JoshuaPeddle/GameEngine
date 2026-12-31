export function installKeyboard(interop) {
    // Arrows and space scroll the page, which a game that fills the window never wants.
    const scrolls = new Set(['ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight', ' ']);
    document.addEventListener('keydown', event => {
        const taken = interop.HandleKeyDown(event.key, event.code, event.shiftKey, event.ctrlKey, event.metaKey);
        if (taken || scrolls.has(event.key)) event.preventDefault();
    });
    document.addEventListener('keyup', event => {
        if (scrolls.has(event.key)) event.preventDefault();
        interop.HandleKeyUp(event.key, event.code, event.shiftKey, event.ctrlKey, event.metaKey);
    });
    window.addEventListener('blur', () => interop.ReleaseKeys());
}
