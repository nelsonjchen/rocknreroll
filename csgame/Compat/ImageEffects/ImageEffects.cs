using UnityEngine;

// Standard Assets image effects used by Reroll. Settings only; the host
// applies the effect to the camera that carries the component.
namespace UnityStandardAssets.ImageEffects
{
    [RequireComponent(typeof(Camera))]
    public class PostEffectsBase : MonoBehaviour
    {
        protected bool CheckResources() => true;
    }

    public class BlurOptimized : PostEffectsBase
    {
        public enum BlurType { StandardGauss, SgxGauss }

        [Range(0f, 2f)] public int downsample = 1;
        [Range(0f, 10f)] public float blurSize = 3f;
        [Range(1f, 4f)] public int blurIterations = 2;
        public BlurType blurType;
        public Shader blurShader;
    }
}

// Post Processing Stack v1: the profile and models compile from the
// recovered sources; the behaviour only carries the profile for the host.
namespace UnityEngine.PostProcessing
{
    [RequireComponent(typeof(Camera))]
    public class PostProcessingBehaviour : MonoBehaviour
    {
        public PostProcessingProfile profile;
        public System.Func<Vector2, Matrix4x4> jitteredMatrixFunc;
        public void ResetTemporalEffects() { }
    }
}
