#nullable enable
using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using Button=Crossing.RidgeInputAcquisition.Button;
using Chord=Crossing.RidgeInputAcquisition.Chord;

namespace Crossing.Editor
{
    public static class RidgeInputSystemTests
    {
        private static void Require(bool ok,string what)
        {
            if (!ok) throw new InvalidOperationException("Ridge Input System failed at "+what);
        }

        // The package's test assembly is not auto-referenced by Assembly-CSharp-Editor.
        // Only fixture setup, its virtual clock and teardown cross that assembly boundary.
#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test, NUnit.Framework.Explicit("Requires a disposable batch Editor")]
#endif
        public static void Run()
        {
            Require(Application.isBatchMode && !Application.isPlaying,"disposable Editor only");
            var type=Type.GetType("UnityEngine.InputSystem.InputTestFixture, Unity.InputSystem.TestFramework",true)!;
            var fixture=Activator.CreateInstance(type)!;
            var clock=type.GetProperty("currentTime")!;
            try
            {
                type.GetMethod("Setup")!.Invoke(fixture,null);
                Require(InputSystem.devices.Count==0,"isolated runtime");
                clock.SetValue(fixture,10d);
                Verify(ms=>clock.SetValue(fixture,10+ms*.001));
            }
            finally { type.GetMethod("TearDown")!.Invoke(fixture,null); }
            Debug.Log("Ridge Input System verified virtual press positions, modifiers, resets and "+
                RidgeInputAcquisition.MaxPending+" stalled transitions.");
        }

        private static void Verify(Action<int> advance)
        {
            var mouse=InputSystem.AddDevice<Mouse>();
            var keyboard=InputSystem.AddDevice<Keyboard>();
            Require(!mouse.native && !keyboard.native,"virtual devices only");
            void MouseAt(int ms,int x,int y,Button buttons=Button.None,ushort count=1)
            {
                var state=new MouseState { position=new Vector2(x,y),displayIndex=1,clickCount=count }
                    .WithButton(MouseButton.Left,(buttons&Button.Left)!=0)
                    .WithButton(MouseButton.Right,(buttons&Button.Right)!=0);
                InputSystem.QueueStateEvent(mouse,state,10+ms*.001);
            }
            void Keys(int ms,params Key[] held)=>InputSystem.QueueStateEvent(keyboard,new KeyboardState(held),10+ms*.001);
            void Frame(int ms) { advance(ms); InputSystem.Update(); }
            void Drag(int start)
            {
                MouseAt(start+1,100,70,Button.Left);
                MouseAt(start+5,151,83,Button.Left);
                MouseAt(start+7,175,90,Button.Left);
                MouseAt(start+10,208,110);
            }

            // Retain the original lost-position control on the pinned package.
            int delivered=0;
            Vector2 first=default;
            void Observe(InputEventPtr e,InputDevice d)
            {
                if (d==mouse && e.IsA<StateEvent>() && delivered++==0)
                    first=mouse.position.ReadValueFromEvent(e);
            }
            InputSystem.settings.disableRedundantEventsMerging=false;
            InputSystem.onEvent+=Observe;
            try { Drag(0); Frame(50); }
            finally { InputSystem.onEvent-=Observe; }
            Require(delivered==2 && first.Equals(new Vector2(175,90)),"merged drag control");

            var bindings=new RidgeBindings();
            foreach (KeyCode k in Enum.GetValues(typeof(KeyCode)))
                if (RidgeBindings.Bindable(k))
                    Require(keyboard[RidgeInputSystem.Physical(k)]!=null,"unmapped key "+k);
            using (var source=new RidgeInputSystem(bindings,true))
            {
                var input=source.Events;
                Require(InputSystem.settings.disableRedundantEventsMerging,"merging disabled");
                void Expect(int ms,int x,int y,Button down,Button up,Chord keys=Chord.None,int clicks=1)
                {
                    Require(input.TryTake(out var e) && e.Device==mouse.deviceId && e.Display==1 && e.Clicks==clicks &&
                        Math.Abs(e.Time-(10+ms*.001))<.000001 && e.Pixel.Equals(new Vector2(x,y)) &&
                        e.Down==down && e.Up==up && e.Keys==keys,"edge "+ms);
                }
                Drag(50);
                Frame(100);
                Expect(51,100,70,Button.Left,Button.None);
                Expect(60,208,110,Button.None,Button.Left);
                Require(!input.TryTake(out _),"drag exactly once");
                input.EndFrame();

                Keys(101,Key.LeftShift);
                MouseAt(103,91,130,Button.Right);
                MouseAt(104,92,131);
                Keys(107);
                Keys(109,Key.RightAlt,Key.X);
                MouseAt(114,227,130,Button.Right,2);
                MouseAt(116,230,129,Button.None,2);
                Keys(120);
                MouseAt(146,880,300);
                Frame(150);
                Expect(103,91,130,Button.Right,Button.None,Chord.Shift);
                Expect(104,92,131,Button.None,Button.Right,Chord.Shift);
                Expect(114,227,130,Button.Right,Button.None,Chord.Alt|Chord.Attack,2);
                Expect(116,230,129,Button.None,Button.Right,Chord.Alt|Chord.Attack,2);
                Require(input.Count==0,"double click exactly once");
                input.EndFrame();

                Require(bindings.Assign(RidgeKey.AttackMove,KeyCode.End),"rebind");
                Keys(151,Key.End);
                MouseAt(151,90,20,Button.Left);
                Frame(200);
                Expect(151,90,20,Button.Left,Button.None,Chord.Attack);
                InputSystem.ResetDevice(mouse);
                Require(input.Interrupted && !input.LeftHeld && input.Count==0,"reset without mouse-up");
                input.EndFrame();
                Keys(201);
                MouseAt(201,91,20,Button.Left);
                Frame(250);
                source.Focus(false);
                MouseAt(251,92,20);
                Frame(300);
                Require(!input.Pressed && !input.LeftHeld && input.Count==0,"background cancellation");
                source.Focus(true);
                MouseAt(301,93,20);
                Frame(350);
                input.EndFrame();

                const int burst=RidgeInputAcquisition.MaxPending;
                for(int i=0;i<burst;i++)
                    MouseAt(351+i,i/2,30+(i&1),(i&1)==0 ? Button.Right : Button.None);
                Frame(350+2500);
                Require(input.Count==burst && !input.Overflow,"modeled stall");
                for(int i=0;i<burst;i++)
                    Expect(351+i,i/2,30+(i&1),(i&1)==0 ? Button.Right : Button.None,(i&1)!=0 ? Button.Right : Button.None);
                input.EndFrame();
                Frame(2900);
                Require(input.Count==0,"no redispatch");
            }
            Require(!InputSystem.settings.disableRedundantEventsMerging,"settings restored");
        }
    }
}
