using CollabXR.Networking;
using CollabXR.VR;
using TMPro;
using UnityEngine;

namespace CollabXR.Colocation
{
    public class CollabSpatialAnchor : MonoBehaviour
    {
		[SerializeField] private TextMeshProUGUI display;
		[SerializeField] private float driftThreshold;
		[SerializeField] private GameObject anchorVisual;

		private OVRSpatialAnchor existingAnchor;

		public void Update()
		{
			if (SessionConfig.Instance.IsColocatedViaQR)
			{
				float drift = transform.position.magnitude;
				if (drift > driftThreshold)
				{
					Calibrate();
				}
				display.text = $"Drift: {drift.ToString("F2")}m\n";
				if(existingAnchor != null)
				{
					display.text += $"Localized={existingAnchor.Localized}\n";
					display.text += $"Tracked={existingAnchor.IsTracked}";
				}
			}
		}

		public void DestroyAnchor()
		{
			existingAnchor = GetComponent<OVRSpatialAnchor>();
			if (existingAnchor != null)
			{
				DestroyImmediate(existingAnchor);
			}
			anchorVisual.SetActive(false);
		}

		public void CreateAnchor(Pose pose)
		{
			DestroyAnchor();
			transform.position = pose.position;
			existingAnchor = gameObject.AddComponent<OVRSpatialAnchor>();
			anchorVisual.SetActive(true);
		}

		public void Calibrate()
		{
			existingAnchor = GetComponent<OVRSpatialAnchor>();
			if (existingAnchor == null)
			{
				return;
			}
			Pose newPose = new Pose(existingAnchor.transform.position, existingAnchor.transform.rotation);
			Pose desiredPose = new(Vector3.zero, Quaternion.identity);
			HardwareRig.Instance.BeginColocation(newPose, desiredPose, false);
		}
    }
}
