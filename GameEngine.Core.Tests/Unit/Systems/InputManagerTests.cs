namespace GameEngine.Core.Tests.Unit.Systems
{
    public class InputManagerTests
    {
        [Test]
        public void PressingKey_UpdatesActionState_AndCallsBoundCallback()
        {
            // Arrange
            var inputManager = new InputManager();
            inputManager.AddAction(GeKeys.W, "MoveForward");

            bool callbackInvoked = false;
            bool callbackValue = false;

            // Bind the action to a callback that sets callbackInvoked and callbackValue
            inputManager.BindAction("MoveForward", isActive =>
            {
                callbackInvoked = true;
                callbackValue = isActive;
            });

            // Act
            inputManager.HandleKeyPress(GeKeys.W);

            // The bound callback is only called in DoActions()
            inputManager.DoActions();

            Assert.Multiple(() =>
            {
                // Assert
                Assert.That(callbackInvoked, Is.True, "Callback was not invoked");
                Assert.That(callbackValue, Is.True, "Callback value should be 'true' after key press");
                Assert.That(inputManager.IsActionActive("MoveForward"), Is.True, "Action state should be true after key press");
            });
        }

        [Test]
        public void ReleasingKey_UpdatesActionState_AndCallsBoundCallback()
        {
            // Arrange
            var inputManager = new InputManager();
            inputManager.AddAction(GeKeys.Space, "Jump");

            bool callbackValue = false;
            inputManager.BindAction("Jump", isActive => callbackValue = isActive);

            // Press the key first
            inputManager.HandleKeyPress(GeKeys.Space);
            inputManager.DoActions();
            Assert.That(callbackValue, Is.True);

            // Act
            // Now release the key
            inputManager.HandleKeyRelease(GeKeys.Space);
            inputManager.DoActions();

            Assert.Multiple(() =>
            {
                // Assert
                Assert.That(callbackValue, Is.False, "Callback value should be 'false' after key release");
                Assert.That(inputManager.IsActionActive("Jump"), Is.False, "Action state should be false after key release");
            });
        }

        [Test]
        public void RemovingAKeyMapping_StopsThatKeyDrivingItsAction()
        {
            // Arrange
            var inputManager = new InputManager();
            inputManager.AddAction(GeKeys.S, "MoveBackward");

            bool callbackValue = true;
            inputManager.BindAction("MoveBackward", isActive => callbackValue = isActive);

            // Act
            inputManager.RemoveAction(GeKeys.S);

            // Try pressing the key for the removed mapping
            inputManager.HandleKeyPress(GeKeys.S);
            inputManager.DoActions();

            Assert.Multiple(() =>
            {
                // Assert
                Assert.That(callbackValue, Is.False, "A key with no mapping must not activate the action");
                Assert.That(inputManager.IsActionActive("MoveBackward"), Is.False);
            });
        }

        // Compiled games hold the numbers, so a key may only ever be added at the end.
        [Test]
        public void KeysKeepTheirNumbers()
        {
            const string InOrder = "Q W E R T Y U I O P A S D F G H J K L Z X C V B N M Space Up Down Left Right "
                + "Enter Escape Shift Ctrl Tab Backspace D0 D1 D2 D3 D4 D5 D6 D7 D8 D9";

            Assert.That(Enum.GetValues<GeKeys>().Select(key => $"{(int)key} {key}"),
                Is.EqualTo(InOrder.Split(' ').Select((name, number) => $"{number} {name}")));
        }

        [Test]
        public void AGameSaysWhichKeysItUses()
        {
            var inputManager = new InputManager();
            inputManager.MapKeys("Pause", GeKeys.Escape, GeKeys.P);

            Assert.That(Enum.GetValues<GeKeys>().Where(inputManager.IsMapped), Is.EquivalentTo(new[] { GeKeys.Escape, GeKeys.P }));
            inputManager.RemoveAction(GeKeys.Escape);
            Assert.That(inputManager.IsMapped(GeKeys.Escape), Is.False);
        }

        [Test]
        public void RemovingAnAction_UnbindsStatesAndCallbacks()
        {
            var inputManager = new InputManager();
            inputManager.AddAction(GeKeys.S, "MoveBackward");

            bool callbackInvoked = false;
            inputManager.BindAction("MoveBackward", _ => callbackInvoked = true);

            inputManager.RemoveAction("MoveBackward");

            inputManager.HandleKeyPress(GeKeys.S);
            inputManager.DoActions();

            Assert.Multiple(() =>
            {
                Assert.That(callbackInvoked, Is.False, "Callback should not be invoked after the action is removed");
                Assert.That(inputManager.IsActionActive("MoveBackward"), Is.False);
            });
        }

        [Test]
        public void TwoKeysOnOneAction_StayActiveWhileEitherIsHeld()
        {
            var inputManager = new InputManager();
            inputManager.AddAction(GeKeys.D, "MoveRight");
            inputManager.AddAction(GeKeys.Right, "MoveRight");

            inputManager.HandleKeyPress(GeKeys.Right);
            inputManager.HandleKeyPress(GeKeys.D);
            inputManager.HandleKeyRelease(GeKeys.D);

            Assert.That(inputManager.IsActionActive("MoveRight"), Is.True,
                "the arrow key is still held, so the action should still be active");

            inputManager.HandleKeyRelease(GeKeys.Right);

            Assert.That(inputManager.IsActionActive("MoveRight"), Is.False,
                "releasing the last key holding an action should end it");
        }

        [Test]
        public void ReleasingAKeyThatWasNeverPressed_DoesNotEndTheAction()
        {
            var inputManager = new InputManager();
            inputManager.AddAction(GeKeys.W, "MoveUp");
            inputManager.AddAction(GeKeys.Up, "MoveUp");

            inputManager.HandleKeyPress(GeKeys.W);
            inputManager.HandleKeyRelease(GeKeys.Up);

            Assert.That(inputManager.IsActionActive("MoveUp"), Is.True);
        }

        [Test]
        public void ResetForgetsHeldKeys()
        {
            var inputManager = new InputManager();
            inputManager.AddAction(GeKeys.N, "NextLevel");
            inputManager.HandleKeyPress(GeKeys.N);

            inputManager.Reset();
            inputManager.AddAction(GeKeys.N, "NextLevel");

            Assert.That(inputManager.IsActionActive("NextLevel"), Is.False,
                "a key held across a reset should not leave the rebuilt action active");
        }
    }
}
