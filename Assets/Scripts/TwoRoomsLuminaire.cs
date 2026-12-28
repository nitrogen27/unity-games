using UnityEngine;

namespace HelloWorldRoom
{
    // One source of truth for both the light and its visible diffuser.
    [ExecuteAlways, DisallowMultipleComponent, RequireComponent(typeof(Light))]
    public sealed class TwoRoomsLuminaire : MonoBehaviour
    {
        public Renderer fixture;
        private static readonly int Bulb = Shader.PropertyToID("_Bulb");
        private Light source;
        private MaterialPropertyBlock block;
        private Vector4 previous;
        private Renderer lastFixture;

        private void OnEnable()
        {
            source = GetComponent<Light>();
            lastFixture = null;
            LateUpdate();
        }

        private void LateUpdate()
        {
            if (!fixture || !source) return;
            Color tint = source.color.linear;
            if (source.useColorTemperature)
                tint *= Mathf.CorrelatedColorTemperatureToRGB(source.colorTemperature);

            Vector4 power = source.isActiveAndEnabled ? tint * source.intensity : Color.black;
            if (lastFixture == fixture && previous == power) return;
            lastFixture = fixture;
            previous = power;
            SetPower(power);
        }

        private void OnDisable()
        {
            if (lastFixture) SetPower(Vector4.zero);
        }

        private void SetPower(Vector4 power)
        {
            block ??= new MaterialPropertyBlock();
            lastFixture.GetPropertyBlock(block);
            block.SetVector(Bulb, power);
            lastFixture.SetPropertyBlock(block);
        }
    }
}
