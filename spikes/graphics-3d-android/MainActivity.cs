using System.Runtime.InteropServices;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Runtime;
using Android.Util;
using Android.Views;
using GameEngine.Core;
using GameEngine.Core.Systems;

namespace Proof3D;

[Activity(Name = "dev.gameengine.proof3d.MainActivity", Label = "3D proof", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTask, ScreenOrientation = ScreenOrientation.Landscape,
    Theme = "@android:style/Theme.Material.NoActionBar.Fullscreen",
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.SmallestScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.Density | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation | ConfigChanges.UiMode)]
public sealed class MainActivity : Activity, ISurfaceHolderCallback
{
    private const string Tag = "Proof3D";

    // The game outlives its window, which Android takes away whenever the player leaves.
    private static Loop? _loop;
    private Orders? _orders;

    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        var assets = Assets!;
        _loop ??= new Loop(new DelegateAssetSource(path =>
        {
            using var file = assets.Open(path);
            var memory = new MemoryStream();
            file.CopyTo(memory);
            memory.Position = 0;
            return memory;
        }), text => Log.Info(Tag, text));
        var window = Window!;
        var attributes = window.Attributes!;
        attributes.LayoutInDisplayCutoutMode = LayoutInDisplayCutoutMode.ShortEdges;
        attributes.PreferredRefreshRate = 60;
        window.Attributes = attributes;
        window.AddFlags(WindowManagerFlags.KeepScreenOn);
        var view = new SurfaceView(this);
        view.Holder!.AddCallback(this);
        SetContentView(view);
        _loop.GaveUp += () => RunOnUiThread(() => SetContentView(new Android.Widget.TextView(this) { Text = "3D stopped working on this phone.", TextSize = 22, Gravity = GravityFlags.Center }));
        _orders = new Orders(this);
        if (OperatingSystem.IsAndroidVersionAtLeast(33)) RegisterReceiver(_orders, new IntentFilter("proof3d.do"), ReceiverFlags.Exported);
        else RegisterReceiver(_orders, new IntentFilter("proof3d.do"));
    }

    protected override void OnDestroy()
    {
        UnregisterReceiver(_orders);
        base.OnDestroy();
    }

    public override void OnWindowFocusChanged(bool focused)
    {
        base.OnWindowFocusChanged(focused);
        if (!focused || !OperatingSystem.IsAndroidVersionAtLeast(30) || Window?.InsetsController is not { } insets) return;
        insets.Hide(WindowInsets.Type.SystemBars());
        insets.SystemBarsBehavior = (int)WindowInsetsControllerBehavior.ShowTransientBarsBySwipe;
    }

    protected override void OnStart() { base.OnStart(); _loop!.Expect(); _loop.Engine.SetHostState(HostState.Inactive); }
    protected override void OnResume() { base.OnResume(); _loop!.Engine.SetHostState(HostState.Active); }
    protected override void OnPause() { _loop!.Engine.SetHostState(HostState.Inactive); base.OnPause(); }
    protected override void OnStop() { _loop!.Engine.SetHostState(HostState.Background); base.OnStop(); }

    public void SurfaceCreated(ISurfaceHolder holder) { }

    public void SurfaceChanged(ISurfaceHolder holder, Android.Graphics.Format format, int width, int height)
    {
        if (_loop!.Showing) { _loop.Resize(width, height); return; }
        nint window = ANativeWindow_fromSurface(JNIEnv.Handle, holder.Surface!.Handle);
        _loop.Begin(window, width, height, () => ANativeWindow_release(window));
    }

    public void SurfaceDestroyed(ISurfaceHolder holder) => _loop!.End();

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null || _loop!.Engine.Systems.TryGet<InputSystem>() is not { } input) return base.OnTouchEvent(e);
        int index = e.ActionIndex;
        Pointer.PointerEvent At(int i) => new(new Vec2(e.GetX(i), e.GetY(i)), e.GetPointerId(i), true);
        switch (e.ActionMasked)
        {
            case MotionEventActions.Down or MotionEventActions.PointerDown: _loop.Touch(e.EventTime * 1_000_000); input.PointerPressed(At(index)); break;
            case MotionEventActions.Move: for (int i = 0; i < e.PointerCount; i++) input.PointerMoved(At(i)); break;
            case MotionEventActions.Up or MotionEventActions.PointerUp: input.PointerReleased(At(index)); break;
            case MotionEventActions.Cancel: input.PointerCancelled(At(index)); break;
        }
        return true;
    }

    private sealed class Orders(MainActivity owner) : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent)
        {
            if (intent?.GetStringExtra("do") is not { } wanted) return;
            if (wanted == "rotate")
            {
                owner.RequestedOrientation = owner.RequestedOrientation == ScreenOrientation.Landscape ? ScreenOrientation.Portrait : ScreenOrientation.Landscape;
            }
            else _loop!.Do(wanted);
        }
    }

    [DllImport("android")] private static extern nint ANativeWindow_fromSurface(nint env, nint surface);
    [DllImport("android")] private static extern void ANativeWindow_release(nint window);
}
