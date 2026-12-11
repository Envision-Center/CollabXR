using System;
using CollabXR.Networking;
using CollabXR.VR;
using Fusion;
using UnityEngine;

namespace CollabXR.Colocation
{
	public class AvatarColocationVisibilityToggle : NetworkBehaviour
	{
		[SerializeField]
		private Networking.NetworkPlayer networkRig;

		[SerializeField]
		private GameObject[] objectsVisibleInColocatedPassthrough;

		[SerializeField]
		private GameObject[] objectsInvisibleInColocatedPassthrough;

		[SerializeField]
		private GameObject[] objectsUsedAsColocationMask;

		public override void Spawned()
		{
			UpdateVisibility();

			PassthroughManager.PassthroughOn.AddListener(OnTogglePassthrough);
			PassthroughManager.OcclusionMethod.AddListener(OnOcclusionMethodChange);
			networkRig.OnColocated += OnLocalColocationChange;
		}

		public override void Despawned(NetworkRunner runner, bool hasState)
		{
			PassthroughManager.PassthroughOn.RemoveListener(OnTogglePassthrough);
			PassthroughManager.OcclusionMethod.RemoveListener(OnOcclusionMethodChange);
			networkRig.OnColocated -= OnLocalColocationChange;
		}

		private void OnTogglePassthrough(bool passthroughOn) => UpdateVisibility();

		private void OnOcclusionMethodChange(OcclusionMethods method) => UpdateVisibility();

		private void OnLocalColocationChange() => UpdateVisibility();

		private void UpdateVisibility()
		{
			bool hideColocatedPlayers = SessionConfig.Instance.IsColocatedViaQR && networkRig.IsColocatedViaQR;

			bool validColocationPassthrough = (hideColocatedPlayers) && PassthroughManager.PassthroughOn.Value;
			bool objectShouldBeVisible = !validColocationPassthrough;
			Debug.Log($"Update vis: {gameObject.name} {NetworkPlayer.LocalPlayer.IsColocatedViaQR} and {networkRig.IsColocatedViaQR}");

			foreach (GameObject g in objectsInvisibleInColocatedPassthrough)
			{
				g.SetActive(objectShouldBeVisible);
			}

			foreach (GameObject g in objectsVisibleInColocatedPassthrough)
			{
				g.SetActive(!objectShouldBeVisible);
			}

			foreach (GameObject g in objectsUsedAsColocationMask)
			{
				g.SetActive(!objectShouldBeVisible && PassthroughManager.OcclusionMethod.Value == OcclusionMethods.Basic);
			}
		}
	}
}
