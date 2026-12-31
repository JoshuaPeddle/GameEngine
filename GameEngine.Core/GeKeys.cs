namespace GameEngine.Core
{
    /*
     * These keys are used to map native key codes to game actions
     * They will be used to create a dictionary that maps keys to actions within the Runners
     * It's done this way to avoid native platform dependencies in the Core project
     *
     * Every runner builds its key map by name. Shift, Ctrl, Backspace and the digits are more
     * than one key on a keyboard, or are called something else by the host, so each runner
     * names those itself. New values go at the end: compiled games hold the numbers.
    */
    public enum GeKeys
    {
        Q, W, E, R, T, Y, U, I, O, P, A, S, D, F, G, H, J, K, L, Z, X, C, V, B, N, M,
        Space,
        Up, Down, Left, Right,

        /// <summary>Enter, also the one of the number pad.</summary>
        Enter,
        /// <summary>Escape. In a browser it also leaves full screen, so offer another key too.</summary>
        Escape,
        /// <summary>Either Shift key.</summary>
        Shift,
        /// <summary>Either Ctrl key. A browser keeps some of its shortcuts, such as Ctrl+W.</summary>
        Ctrl,
        Tab,
        Backspace,
        /// <summary>The digit 0, above the letters or on the number pad. The others are D1 to D9.</summary>
        D0,
        D1, D2, D3, D4, D5, D6, D7, D8, D9
    }
}
