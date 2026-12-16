using System.Collections.Generic;
using CollabXR.Colocation;
using UnityEngine;

namespace CollabXR
{
    public class TrackablePreview : MonoBehaviour
    {
		public List<Pose> sampledPoses;
		public List<SpriteRenderer> sprites;
		private Pose lastPose;
		public void Sample(Pose p, Rect size)
		{
			// check if the pose is slightly different to make sure it's a new sample (disabled in editor)
			#if !UNITY_EDITOR
			if (p.position == lastPose.position)
			{
				return;
			}
			#endif
			lastPose = p;
			sampledPoses.Add(lastPose);
			transform.position = lastPose.position;
			transform.rotation = lastPose.rotation;
			transform.localScale = new Vector3(size.x*2, size.y*2, 1);

			foreach (SpriteRenderer sprite in sprites)
			{
				sprite.color = Color.Lerp(Color.red, Color.green, (float) sampledPoses.Count / (float) MetaQuestRoomCodeScanner.sampleGoal);
			}
		}

		public Vector3 GetCorrectedAveragePosition()
		{
			// calculate average position
			Vector3 avg = Vector3.zero;
			for (int i = 0; i < sampledPoses.Count; ++i)
			{
				avg += sampledPoses[i].position;
			}
			avg /= sampledPoses.Count;

			// calculate standard deviation
			float stdeviation = 0;
			for (int i = 0; i < sampledPoses.Count; ++i)
			{
				float deviation = Vector3.Distance(sampledPoses[i].position, avg);
				stdeviation += Mathf.Pow(deviation, 2);
			}
			stdeviation /= (sampledPoses.Count);
			stdeviation = Mathf.Sqrt(stdeviation);

			// calculate corrected average
			Vector3 correctedAvg = Vector3.zero;
			int samplesCounted = 0;
			for (int i = 0; i < sampledPoses.Count; ++i)
			{
				float deviation = Vector3.Distance(sampledPoses[i].position, avg);
				if(Mathf.Abs(deviation) <= stdeviation)
				{
					correctedAvg += sampledPoses[i].position;
					samplesCounted++;
				}
			}
			correctedAvg /= samplesCounted;
			Debug.Log($"TrackablePreview calculated corrected average = {correctedAvg}, stdev = {stdeviation}, samples counted = {samplesCounted}/{sampledPoses.Count}");
			return correctedAvg;
		}
    }
}
