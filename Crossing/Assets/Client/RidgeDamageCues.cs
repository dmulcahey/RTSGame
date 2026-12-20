#nullable enable
using UnityEngine;

namespace Crossing
{
    // Persistent condition belongs to the visible model. Neither a historic hit
    // nor a payment is needed to restore the right surface at a paused seek.
    // Never infer a disabled module, casualty or loss of power from health.
    internal sealed class RidgeCondition
    {
        internal static readonly int Amount = Shader.PropertyToID("_RidgeLoss");
        private static readonly int Area = Shader.PropertyToID("_RidgeScar");
        private static readonly MaterialPropertyBlock paint = new();
        private readonly Transform shell;
        private readonly LOD[] levels;
        private readonly Panel panel;
        private float amount;

        internal static float Loss(int health, int maximum) =>
            health > 0 && health < maximum ? (maximum - health) / (float)maximum : 0;

        internal static float Loss(Contact unit) =>
            unit.BuildTicks == 0 ? Loss(unit.Health, unit.Maximum) : 0;

        // Shell metres in the unposed master. Negative radius selects folded
        // Far Shore sheet. The final measurement is the maximum depression
        // of the actual LOD0 triangle under this point, in millimetres. A
        // broad rigid face can bridge the press with its centre unchanged.
        private readonly struct Panel
        {
            internal readonly Vector4 Skin;
            private readonly float drop;

            internal Panel(float x, float y, float z, float radius, float dropMm = 0)
            {
                Skin = new Vector4(x,y,z,radius);
                drop = .001f * dropMm;
            }

            // RidgeYield lowers each rest vertex in proportion to loss².
            internal Vector3 Point(float loss) =>
                new Vector3(Skin.x, Skin.y - drop * loss * loss, Skin.z);
        }

        private static Panel Deck(bool heavy, Side side) => side == Side.Custodians
            ? heavy ? new Panel(.298f,.765f,.375f,.244f,9.64f) : new Panel(.3833f,.9305f,.2976f,.238f,13.97f)
            : heavy ? new Panel(.336f,.763f,.334f,-.264f,14.16f) : new Panel(.274f,.8338f,.355f,-.246f,11.28f);

        internal static void Bind(Material material, bool heavy, Side side) =>
            material.SetVector(Area, Deck(heavy,side).Skin);

        internal static Vector3 DeckPoint(Contact unit, Side side) =>
            Deck(RidgeCompany.Armoured(unit.Kind,side),side).Point(Loss(unit));

        private static Panel Register(string part, Side side) => part switch
        {
            "Base" => side == Side.Custodians ? new Panel(.54f,2.099f,-.14f,.46f,10.66f)
                                             : new Panel(.32f,2.324f,-.18f,-.29f,15.58f),
            "WatchPierCU" => new Panel(.4307876f,1.9539914f,-.48885158f,.35f,23.45f),
            "CommandArchCU" => new Panel(1.58f,3.05f,-1.27f,.94f,29.84f),
            "CommandDrumFS" or "CommandKilnFS" => new Panel(1.58f,2.903f,-1.27f,-.94f,19.76f),
            "DockCanopyCU" or "DockCanopyFS" => Canopy(side,.68f),
            // The loading hall's inspection cover has a vertex at the press centre.
            "DepotCanopyCU" or "DepotCanopyFS" => Canopy(side,32f),
            // RidgeWreckGeometry's collapsed walker body at its new datum.
            "WreckCU" => new Panel(.3833f,.4595f,.2976f,.27f),
            "WreckFS" => new Panel(.274f,.3628f,.355f,-.27f),

            "DockCU" => new Panel(7.8f,4.0428f,-1.8398f,2.36f,27.75f),
            "DockFS" => new Panel(7.8f,4.004f,-2.3f,-1.65f,29.08f),
            "Beachcomb" => new Panel(1.33f,.67f,-2.3f,-.98f),
            "Rill" => new Panel(1.47f,.839f,-2,.99f,20.6f),
            "Sundog" => new Panel(1.53f,.79f,-2.04f,-1.04f,22.67f),
            "Cutwater" => new Panel(1.45f,1.608f,-2.03f,1.04f),
            "Pilgrim" => new Panel(2.78f,1.451f,-2.2f,-1.48f,20.32f),
            "Blueway" => new Panel(2.76f,1.321f,-2,1.48f),

            RidgeCivicModel.Hall => new Panel(6.3317f,9.4173f,5.8285f,2.15f,26.56f),
            RidgeCivicModel.Clinic => new Panel(-7.12f,6.976f,-1.12f,1.93f,26.23f),
            RidgeCivicModel.Station => new Panel(4.82f,3.105f,-2.26f,1.45f,32),
            RidgeCivicModel.Cradle => new Panel(4.6506f,5.097f,-.7894f,1.62f,31.45f),
            RidgeCivicModel.Ward => new Panel(.56f,3.11f,-.61f,.53f),
            RidgeCivicModel.Bailiff => new Panel(1.3012f,1.8804f,.5003f,.62f,13.58f),
            // Front fender, clear of the wheel's full swept circumference.
            RidgeCollectors.Sluice => new Panel(1.56f,.9675f,.8132f,.32f,19.7f),
            RidgeCollectors.Sifter => new Panel(1.4015f,.9799f,-1.0415f,-.62f,30.49f),
            RidgeKilnModel.Skid => new Panel(5.6f,.38f,-3.5f,-1.03f,15.06f),
            RidgeKilnModel.Apron => new Panel(-5.45f,1.438f,0,-1.28f,5.15f),
            RidgeKilnModel.Cup => new Panel(.364f,1.096f,-.037f,-.21f,12.83f),
            RidgeKilnModel.Post => new Panel(.21f,1.9085f,-.2241f,-.245f,15.18f),
            RidgeKilnModel.Bed => new Panel(1.1f,.659f,-.4f,-.43f,.06f),
            // Between hip sockets 1 and 2, below the travelling strike ring.
            RidgeKilnModel.Rim => new Panel(1.155f,.787f,-.05f,-.435f,27.3f),
            RidgeLandmarkKit.Coach => new Panel(3.95f,6.057f,4,1.96f,31.37f),
            RidgeLandmarkKit.Deck => new Panel(3.85f,1.571f,-2.04f,-1.18f),
            _ => default
        };

        private static Panel Canopy(Side side, float dropMm) =>
            new Panel(1.58f,3.455f,-1.27f,side == Side.Custodians ? .93f : -.93f,dropMm);

        internal RidgeCondition(Transform body, Side faction)
        {
            // Bind just the primary opaque LOD group. Child glass, operators,
            // tools, held cargo and independently rotating heads have their own
            // groups and must never inherit the shell's property block.
            var group = body.GetComponentInChildren<LODGroup>(true);
            shell = group.transform;
            panel = Register(shell.name,faction);
            levels = group.GetLODs();
        }

        internal Vector3 Point => shell.TransformPoint(panel.Point(amount));
        internal void Show(Contact unit) => Set(Loss(unit));
        internal void Clear() => Set(0);

        internal static void Broken(Transform frame, Side side) =>
            new RidgeCondition(frame,side).Set(1);

        private void Set(float loss)
        {
            if (loss == amount || panel.Skin.w == 0) return;
            amount = loss;
            if (loss > 0)
            {
                paint.SetVector(Area,panel.Skin);
                paint.SetFloat(Amount,loss);
            }
            foreach (var level in levels)
                foreach (var part in level.renderers)
                    part.SetPropertyBlock(loss > 0 ? paint : null);
        }
    }
}
