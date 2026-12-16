using System;
using System.Collections.Generic;
using CollabXR.Networking;
using CollabXR.VR;
using Meta.XR.MRUtilityKit;
using UnityEngine;

namespace CollabXR.Colocation
{
	public class MetaQuestRoomCodeScanner : IRoomCodeScanner
	{
		private static bool isScanning;

		public event Action<bool> Toggled = delegate { };

		public const int sampleGoal = 10; // amount of QR code samples to gather. magic number determined by vibes

		Dictionary<MRUKTrackable, TrackablePreview> sampledTrackables = new Dictionary<MRUKTrackable, TrackablePreview>(); // payload string : number of samples

		// todo stop after returning

		public async void Scan()
		{
			try
			{
				if (isScanning)
					return;
				isScanning = true;

				MRUK mruk = MRUK.Instance;

				if (!mruk.QRCodeTrackingSupported)
					throw new Exception("QR tracking isn't supported on this device!");

				EnableQRTracking(true);
				Toggled.Invoke(true);

				List<MRUKTrackable> allTracked = new();
				MRUKTrackable trackedCode = null;
				Transform t = null;

				while (trackedCode == null)
				{
					if (!isScanning)
						return;
					await Awaitable.NextFrameAsync();

					mruk.GetTrackables(allTracked);
					foreach (MRUKTrackable trackable in allTracked)
					{
						if (trackable.TrackableType == OVRAnchor.TrackableType.QRCode)
						{
							Transform codeTransform = trackable.transform;
							if (!sampledTrackables.ContainsKey(trackable))
							{
								TrackablePreview newPreview = HardwareRig.Instance.GenerateTrackablePreview(codeTransform);
								sampledTrackables.Add(trackable, newPreview);
							}

							TrackablePreview preview = sampledTrackables[trackable];
							preview.Sample(new Pose(codeTransform.position, codeTransform.rotation), trackable.PlaneRect.Value);
							if (preview.sampledPoses.Count >= sampleGoal)
							{
								trackedCode = trackable;
								t = trackedCode.transform;
								t.position = preview.GetCorrectedAveragePosition();
								break;
							}
						}
					}
				}

				// align headset
				Pose pose = new(t.position, t.rotation);
				Vector3 flatForward = pose.forward;
				if (Mathf.Abs(flatForward.y) > 0.5f)
					flatForward = pose.up;
				flatForward.y = 0;
				flatForward = flatForward.normalized;
				pose.rotation = Quaternion.LookRotation(flatForward, Vector3.up);

				Pose desiredPose = new(Vector3.zero, Quaternion.identity);
				HardwareRig.Instance.BeginColocation(pose, desiredPose, true);

				// connect to room
				string roomCode = trackedCode.MarkerPayloadString;
				if (roomCode == null)
					throw new Exception("QR code does not contain text usable as a room code!");
				if (!NetworkManager.Runner.IsConnectedToServer)
					NetworkManager.Instance.Connect("ecdevroom");
			}
			finally
			{
				Stop();
			}
		}

		public void Stop()
		{
			if (!isScanning)
				return;
			isScanning = false;
			EnableQRTracking(false);
			Toggled.Invoke(false);

			foreach (KeyValuePair<MRUKTrackable, TrackablePreview> sampledPreview in sampledTrackables)
			{
				GameObject.Destroy(sampledPreview.Value.gameObject);
			}
			sampledTrackables.Clear();
		}

		private static void EnableQRTracking(bool b)
		{
			MRUK.Instance.SceneSettings.TrackerConfiguration = new OVRAnchor.TrackerConfiguration { QRCodeTrackingEnabled = b };
		}
	}
}
