#nullable enable
using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using Button=Crossing.RidgeInputAcquisition.Button;
using Chord=Crossing.RidgeInputAcquisition.Chord;

namespace Crossing
{
    // Field selections and orders own their pointer edges. Keyboard controls, text
    // editing and non-field modes retain their separate frame-based input.
    internal sealed class RidgeInputSystem : IDisposable
    {
        private readonly RidgeBindings bindings;
        private KeyCode boundAttack;
        private Key physicalAttack;
        private static int readers;
        private static bool priorMergeSetting;
        private bool disposed;
        internal readonly RidgeInputAcquisition Events=new RidgeInputAcquisition();
        internal bool Focused { get; private set; }

        internal RidgeInputSystem(RidgeBindings bindings,bool focused)
        {
            this.bindings=bindings;
            Focus(focused);
            // Package 6.7 can merge the first held samples before onEvent, losing
            // the actual press position. Only the active desk needs this setting.
            if (readers++==0)
            {
                priorMergeSetting=InputSystem.settings.disableRedundantEventsMerging;
                InputSystem.settings.disableRedundantEventsMerging=true;
            }
            InputSystem.onEvent+=Acquire;
            InputSystem.onDeviceChange+=DeviceChange;
            Application.focusChanged+=Focus;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed=true;
            Application.focusChanged-=Focus;
            InputSystem.onDeviceChange-=DeviceChange;
            InputSystem.onEvent-=Acquire;
            if (--readers==0) InputSystem.settings.disableRedundantEventsMerging=priorMergeSetting;
            Events.Cancel();
        }

        internal void Focus(bool focused)
        {
            Focused=focused;
            Events.Focus(focused);
        }

        private void DeviceChange(InputDevice device,InputDeviceChange change)
        {
            if (device is Mouse && change is InputDeviceChange.Disabled or InputDeviceChange.Removed or
                InputDeviceChange.Disconnected or InputDeviceChange.SoftReset or InputDeviceChange.HardReset)
                Events.ResetDevice(device.deviceId);
        }

        // The legacy preference stores physical KeyCodes. All bindable keys have
        // the same Key name except the number row. Re-resolve only on rebind.
        internal static Key Physical(KeyCode key)=>
            (Key)Enum.Parse(typeof(Key),key is >=KeyCode.Alpha0 and <=KeyCode.Alpha9 ?
                "Digit"+(key-KeyCode.Alpha0) : key.ToString());

        private Chord HeldKeys()
        {
            var keyboard=Keyboard.current;
            if (keyboard==null || !keyboard.enabled) return Chord.None;
            var attack=bindings.Key(RidgeKey.AttackMove);
            if (attack!=boundAttack)
            {
                physicalAttack=Physical(attack);
                boundAttack=attack;
            }
            return (keyboard.shiftKey.isPressed ? Chord.Shift : Chord.None) |
                (keyboard.altKey.isPressed ? Chord.Alt : Chord.None) |
                (keyboard[physicalAttack].isPressed ? Chord.Attack : Chord.None);
        }

        private static T Read<T>(InputControl<T> control,InputEventPtr source) where T:struct =>
            control.ReadValueFromEvent(source,out var value) ? value : control.ReadValue();

        private void Acquire(InputEventPtr source,InputDevice device)
        {
            if (!Focused || source.handled || device is not Mouse mouse ||
                !(source.IsA<StateEvent>() || source.IsA<DeltaStateEvent>())) return;
            // Read each changed value from the event before the device advances.
            // For partial events only, unchanged controls retain their last value.
            var buttons=(Read(mouse.leftButton,source)>.5f ? Button.Left : Button.None) |
                (Read(mouse.rightButton,source)>.5f ? Button.Right : Button.None);
            Events.Capture(mouse.deviceId,source.time,Read(mouse.position,source),Read(mouse.displayIndex,source),
                Read(mouse.clickCount,source),buttons,HeldKeys());
        }
    }
}
