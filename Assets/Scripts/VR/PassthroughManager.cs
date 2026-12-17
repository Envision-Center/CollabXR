using CollabXR.Desktop;
using CollabXR.Environments;
using CollabXR.ModExtras;
using CollabXR.ModPackager.EnvironmentExtras;
using Meta.XR.EnvironmentDepth;
using UnityEngine;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features.Meta;

namespace CollabXR.VR
{
	public enum OcclusionMethods
	{
		Basic,
		LiveDepth,
	}

	public class PassthroughManager : SingletonBehavior<PassthroughManager>
	{
		[SerializeField]
		private Camera mainCamera;

		[SerializeField]
		private OVRPassthroughLayer ovrLayer;

		public EnvironmentDepthManager depthManager;

		[SerializeField]
		private bool passthroughOnInitial;

		[SerializeField]
		private OcclusionMethods occlusionMethodInitial;

		public static bool SkyboxOnInPassthrough;
		public static bool WaitingForCameraHardwareDelay;
		public static readonly EventVariable<bool> PassthroughOn = new();
		public static readonly EventVariable<OcclusionMethods> OcclusionMethod = new();
		Material storedSkybox;

		protected override void Awake()
		{
			base.Awake();

			PassthroughOn.AddListener(OnSetPassthrough);
			OcclusionMethod.AddListener(OnOcclusionMethodChange);
			if (HardwareConfig.IsMetaDevice)
			{
				ovrLayer.passthroughLayerResumed.AddListener(FinishWaitingForCameraHardwareDelay);
			}
			else if (HardwareConfig.type == HardwareType.Desktop)
			{
				EnvironmentManager.Instance?.OnEnvironmentLoadComplete.AddListener(SwapEnvironmentSkybox);
			}
		}

		private void Start()
		{
			Debug.Log($"Starting passthrough.. {PassthroughOn.Value}");
			PassthroughOn.Value = HardwareConfig.IsMetaDevice ? OVRManager.IsPassthroughRecommended() : passthroughOnInitial;
			OcclusionMethod.Value = occlusionMethodInitial;
			SetOcclusionLiveDepth(OcclusionMethod.Value == OcclusionMethods.LiveDepth);
			UpdateOcclusionSystem();
			OnSetPassthrough(PassthroughOn.Value);
		}

		private void OnSetPassthrough(bool b)
		{
			Debug.Log("Setting Passthrough: " + PassthroughOn.Value);
			if (HardwareConfig.IsMetaDevice)
			{
				OVRManager.instance.isInsightPassthroughEnabled = PassthroughOn.Value;
				if (PassthroughOn.Value)
					WaitingForCameraHardwareDelay = true;
			}

			UpdateSkyboxVisibility();
			SetOcclusionLiveDepth(PassthroughOn.Value);
			TriggerScenePassthroughEvents();
			UpdateOcclusionSystem();
		}

		public void TriggerScenePassthroughEvents()
		{
			if (EnvironmentManager.Instance == null)
			{
				Debug.LogError("Passthrough: Environment Manager instance not found");
				return;
			}

			EnvironmentScene scene = EnvironmentManager.Instance.currentEnvInstance;
			if (scene)
			{
				Debug.Log("PassthroughManager: Triggering environment passthrough change event");
				scene.passthroughEvents.HandlePassthroughChange(PassthroughOn.Value);
			}
		}

		public void SetSkyboxOnInPassthrough(bool b)
		{
			Debug.Log("Setting SkyboxOnInPassthrough: " + b);
			SkyboxOnInPassthrough = b;
			UpdateSkyboxVisibility();
		}

		public void FinishWaitingForCameraHardwareDelay(OVRPassthroughLayer layer)
		{
			Debug.Log("Finishing waiting for camera hardware delay");
			WaitingForCameraHardwareDelay = false;
			UpdateSkyboxVisibility();
		}

		private void UpdateSkyboxVisibility()
		{
			Debug.Log("Trying to update skybox visibility");
			if (!WaitingForCameraHardwareDelay && HardwareConfig.type != HardwareType.Desktop)
			{
				Debug.Log($"Updating skybox visibility: PassthroughOn={PassthroughOn.Value}, SkyboxOnInPassthrough={SkyboxOnInPassthrough}");
				bool renderPassthrough = PassthroughOn.Value && !SkyboxOnInPassthrough;
				mainCamera.clearFlags = renderPassthrough ? CameraClearFlags.Color : CameraClearFlags.Skybox;
				mainCamera.backgroundColor = Color.clear;

				// Toggle boundary visibility
				// https://docs.unity3d.com/Packages/com.unity.xr.meta-openxr@2.6/manual/features/boundary-visibility.html
				BoundaryVisibilityFeature boundaryVisibility = OpenXRSettings.Instance.GetFeature<BoundaryVisibilityFeature>();

				// We could toggle boundaries for when we're in VR or not...
				//XrBoundaryVisibility visibilityState = renderPassthrough ? XrBoundaryVisibility.VisibilitySuppressed : XrBoundaryVisibility.VisibilityNotSuppressed;

				// But we may just want to force boundaries to always be off for now
				// TODO: make a setting that determines whether boundary visibility is suppressed in VR or not
				XrBoundaryVisibility visibilityState = XrBoundaryVisibility.VisibilitySuppressed;

				var result = boundaryVisibility.TryRequestBoundaryVisibility(visibilityState);
				if ((int)result == BoundaryVisibilityFeature.XR_BOUNDARY_VISIBILITY_SUPPRESSION_NOT_ALLOWED_META)
				{
					Debug.LogError("Passthrough: suppressing boundary not allowed");
				}
				else if (result < 0)
				{
					Debug.LogError($"Passthrough: failed to set boundary visibility to {visibilityState}: error {result}");
				}
			}
		}

		private void OnOcclusionMethodChange(OcclusionMethods method)
		{
			UpdateOcclusionSystem();
		}

		private void UpdateOcclusionSystem()
		{
			Debug.Log("Updating occlusion system");
			bool liveDepthSupported = depthManager != null && EnvironmentDepthManager.IsSupported;
			bool occlusionOn = PassthroughOn.Value && OcclusionMethod.Value == OcclusionMethods.LiveDepth && liveDepthSupported;

			if (depthManager == null)
			{
				Debug.LogWarning("PassthroughManager: no EnvironmentDepthManager assigned, live depth occlusion is unavailable.");
				return;
			}

			if (occlusionOn)
			{
				depthManager.enabled = true;
				depthManager.OcclusionShadersMode = OcclusionShadersMode.SoftOcclusion;
			}
			else
			{
				depthManager.enabled = false;
				depthManager.OcclusionShadersMode = OcclusionShadersMode.None;
			}
		}

		public void SwapEnvironmentSkybox()
		{
			storedSkybox = RenderSettings.skybox;
			if (HardwareConfig.type == HardwareType.Desktop && !PassthroughOn.Value)
			{
				storedSkybox = Webcam.Instance.GetWebcamSkybox();
			}
		}

		public void TogglePassthrough() => PassthroughOn.Value = !PassthroughOn.Value;

		public void SetOcclusionLiveDepth(bool value)
		{
			OcclusionMethod.Value = value ? OcclusionMethods.LiveDepth : OcclusionMethods.Basic;
		}

		public void AddDepthMask(DepthMask mesh)
		{
			depthManager.MaskMeshFilters.AddRange(mesh.filters);
			mesh.OnMeshDestroyed.AddListener(
				delegate
				{
					foreach (MeshFilter filter in mesh.filters)
					{
						depthManager.MaskMeshFilters.Remove(filter);
					}
				}
			);
		}

		protected override void OnDestroy()
		{
			base.OnDestroy();
		}
	}
}
