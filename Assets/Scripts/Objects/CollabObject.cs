using System.Collections.Generic;
using System.Linq;
using CollabXR.ModExtras;
using CollabXR.ModExtras.Annotation;
using CollabXR.ModLoader;
using CollabXR.Networking;
using CollabXR.Objects.Linker.Network;
using CollabXR.Objects.Linker.Sockets;
using CollabXR.VR;
using Cysharp.Threading.Tasks;
using Fusion;
using Fusion.Addons.Physics;
using SaintsField.Playa;
using UnityEngine;
using UnityEngine.Events;
using WebSocketSharp;

namespace CollabXR.Objects
{
	public enum ObjectState
	{
		Alive,
		ShouldBeDeleted,
		WaitingForAuthority,
		WillBeDeleted,
	}

	public class CollabObject : SpawnableObject
	{
		/// <summary>
		/// Maximum number of replicated socket connections an object can have.
		/// Note that the data consumer owns the connection!
		/// </summary>
		private const int SOCKET_CAPACITY = 4;

		public CollabObjectData Data { get; private set; }

		/// <summary>
		/// Catalogue category this object belongs to. Used to identify a prefab for spawning.
		/// </summary>
		[Networked]
		public NetworkString<_32> Category { get; set; }

		/// <summary>
		/// Dataset or prefab name this object belongs to. Used to identify a prefab for spawning.
		/// </summary>
		[Networked]
		public NetworkString<_32> DataName { get; set; }

		[Networked]
		public bool HasData { get; set; }
		public UnityEvent FinishedLoading;

		/// <summary>
		/// An array of local sockets that can be indexed for network synchronization.
		/// </summary>
		[ShowInInspector]
		private SocketBase[] sockets = null;

		[Networked, Capacity(SOCKET_CAPACITY), OnChangedRender(nameof(SetSocketLinks)), ShowInInspector]
		public NetworkLinkedList<NetworkLinkerSocketConnection> socketLinks => default;
		private List<Coroutine> socketAwaitingLoad = new List<Coroutine>();

		private GameObject dataRoot;
		private AssetReference<GameObject> prefabReference;

		/// <summary>
		/// The instantiated mod under this object once loading has finished.
		/// </summary>
		public GameObject DataRoot => dataRoot;

		/// <summary>
		/// Passes an asset reference the spawner already loaded to skip reloading
		/// Used to determine whether this mod is a physics mod or a regular mod
		/// </summary>
		public void UsePreloadedPrefab(AssetReference<GameObject> reference)
		{
			prefabReference = reference;
		}

		public void SetNetworkedData(string folder, string asset)
		{
			Category = folder;
			DataName = asset;
			HasData = true;
			if (folder != Category || asset != DataName)
			{
				Debug.LogWarning("String folder/name are too long! Truncated to " + Category + "/" + DataName);
			}
		}

		private void Awake()
		{
			DontDestroyOnLoad(gameObject);
		}

		private void OnDestroy()
		{
			if (sockets != null)
			{
				// Free up event listeners for garbage collection
				foreach (SocketBase socket in sockets)
				{
					if (socket != null)
					{
						// Whenever a socket gets connected/disconnected, propogate updates to network peers
						socket.eventConnected.RemoveListener(UpdateSocketLinks);
						socket.eventDisconnected.RemoveListener(UpdateSocketLinks);
					}
				}
			}

			TryReleaseData();
		}

		public override void Spawned()
		{
			base.Spawned();
			InitializePrefab();
			InitializePhysics();
			DepthMask mask = GetComponentInChildren<DepthMask>();
			if (mask != null)
			{
				PassthroughManager.Instance.AddDepthMask(mask);
			}
		}

		private CollabObjectData FindDataset()
		{
			return MainLibraryRef.Instance.FindData(Category.ToString(), DataName.ToString());
		}

		private void InitializePrefab()
		{
			Data = FindDataset();

			// Object is not built-in and has not been previously loaded
			if (Data == null)
			{
				// Only spawn placeholder box if this Object has Data (aka isn't a drawing)
				if (!Category.ToString().IsNullOrEmpty() && DataName.Value.ToString().IsNullOrEmpty())
				{
					// Wait for the object to load before finalizing prefab
					MainLibraryRef.Instance.onNewDataLoad.AddListener(CheckIfDataLoaded);
				}
				else
				{
					// This is not a mod prefab, likely a brush stroke.
					// Do not initialize sockets.
				}
				return;
			}

			if (Data.prefab == null) // This is a mod, data must be streamed in
			{
				dataRoot = Instantiate(MainLibraryRef.Instance.placeholderPrefab, transform);
				dataRoot.name = MainLibraryRef.Instance.placeholderPrefab.name;
				CollabObjectPreview preview = dataRoot.GetComponent<CollabObjectPreview>();
				preview.LoadData(Data);

				dataRoot.GetComponent<CollabObjectPreview>()?.EnableLoadingAnimation(true, Data.availableOnThisPlatform);
				dataRoot.GetComponent<CollabObjectPreview>()?.SpawnWithCollider();
				LoadModPrefab().Forget(); // Finalizes mod as soon as it finishes loading
				return;
			}

			// This is a built-in object
			FinalizeModPrefab(prefabReference?.Value);
		}

		private async UniTaskVoid LoadModPrefab()
		{
			// If this is a mod and not a built-in CollabXR object...
			if (Data.modGUID != null)
			{
				// Waits for mod data to finish loading unless the spawner already loaded it
				if (prefabReference == null)
					prefabReference = await ModManager.LoadAsset<GameObject>(Data.modGUID, Data.assetGUID);

				// End the loading animation
				dataRoot.GetComponent<CollabObjectPreview>()?.EnableLoadingAnimation(false, Data.availableOnThisPlatform);
				GameObject.Destroy(dataRoot);

				// Perform any final setup as necessary
				FinalizeModPrefab(prefabReference.Value);
			}
		}

		/// <summary>
		/// Instantiates the final prefab and applies any necessary build steps (such as sockets).
		/// </summary>
		/// <param name="prefab"></param>
		private void FinalizeModPrefab(GameObject prefab)
		{
			if (prefab != null)
			{
				dataRoot = Instantiate(prefab, transform);
				dataRoot.name = prefab.name;
				BuildSockets(dataRoot);
			}
			// Built-in mods should not need to build sockets at runtime

			EnumerateSockets();
			if (HasStateAuthority)
			{
				UpdateSocketLinks(); // Replicate current socket state to other clients
			}
			else
			{
				SetSocketLinks(); // Initial socket link state before other changes are replicated
			}
			FinishedLoading.Invoke();
		}

		public void CheckIfDataLoaded()
		{
			Data = FindDataset();
			if (Data != null)
			{
				MainLibraryRef.Instance.onNewDataLoad.RemoveListener(CheckIfDataLoaded);
				GameObject.Destroy(dataRoot);
				InitializePrefab();
				FinishedLoading.Invoke();
			}
		}

		public string GetWristText()
		{
			return Data.formattedName;
		}

		public CollabObjectData GetData()
		{
			return Data;
		}

		public void TryReleaseData()
		{
			if (prefabReference != null)
			{
				ModManager.ReleaseAsset<GameObject>(prefabReference);
			}
		}

		/// <summary>
		/// Creates a corresponding Socket Output for every Socket Annotation on the given object.
		/// </summary>
		/// <param name="root">Collab Object to build sockets for.</param>
		private void BuildSockets(GameObject root)
		{
			SocketAnnotation[] annotations = root.GetComponentsInChildren<SocketAnnotation>(true);
			foreach (SocketAnnotation annotation in annotations)
			{
				if (!annotation.enabled)
				{
					continue; // Skip instancing annotations that are disabled
				}

				GameObject annotationObject = annotation.gameObject;
				SocketOutput socket = annotationObject.AddComponent<SocketOutput>();
				socket.Initialize(annotation);
			}
		}

		/// <summary>
		/// Walks through all sockets in the object and builds a list of them for network synchronization.
		/// </summary>
		private void EnumerateSockets()
		{
			sockets = gameObject.GetComponentsInChildren<SocketBase>(false);
			foreach (SocketBase socket in sockets)
			{
				// Whenever a socket gets connected/disconnected, propogate updates to network peers
				socket.eventConnected.AddListener(UpdateSocketLinks);
				socket.eventDisconnected.AddListener(UpdateSocketLinks);
			}
		}

		/// <summary>
		/// When not state authority, update socket connections to match.
		/// </summary>
		private void SetSocketLinks()
		{
			Debug.Log($"Set Socket Links on {name}, authority {HasStateAuthority}, sockets #{sockets.Length}, links #{socketLinks.Count}");
			// Do nothing if we have state authority, or no sockets
			if (HasStateAuthority || sockets.Length == 0)
			{
				return;
			}

			// Stop all existing coroutines so we do not double-up
			foreach (Coroutine routine in socketAwaitingLoad)
			{
				if (routine != null)
				{
					StopCoroutine(routine);
				}
			}
			socketAwaitingLoad.Clear();

			// Prune existing connections
			for (int i = 0; i < sockets.Length; i++)
			{
				// Given our socket...
				SocketBase fromSocket = sockets[i];

				// For each connected socket it is connected TO...
				// Iterate backwards so enumeration does not fail due to changing base array
				for (int j = fromSocket.connections.Count - 1; j >= 0; j--)
				{
					SocketBase toSocket = fromSocket.connections[j];
					bool connectionDesired = false;

					// Find the respective socket owner and CollabObject...
					NetworkObject toObject = toSocket.GetNetworkObject();
					CollabObject toCollabObject;
					if (toObject != null && toObject.transform.TryGetComponent(out toCollabObject))
					{
						// Get socket index for comparison
						int toSocketId = toCollabObject.FindSocketId(toSocket);

						// ...and validate that we want the connection.
						foreach (NetworkLinkerSocketConnection link in socketLinks)
						{
							// Link is still synchronized over network, do not drop it
							if ((int)link.fromSocketIndex == i && link.toObject == toObject.Id && (int)link.toSocketIndex == toSocketId)
							{
								connectionDesired = true;
								break;
							}
						}
					}

					if (!connectionDesired)
					{ // If we found no link indicating a desired connection, prune the actual connection
						fromSocket.Disconnect(toSocket);
						//Debug.Log(string.Format("Pruned link {0}:{1} -> {2}", Id, i, toObject?.Id));
					}
				}
			}

			// Form new connections as necessary
			foreach (NetworkLinkerSocketConnection link in socketLinks)
			{
				socketAwaitingLoad.Add(StartCoroutine(CreateSocketLink(link)));
			}

			Debug.Log(socketLinks);
		}

		/// <summary>
		/// Synchronizes a single link, waiting for objects to load via coroutines.
		/// </summary>
		/// <param name="link">Link to create if it does not already exist</param>
		/// <returns></returns>
		private System.Collections.IEnumerator CreateSocketLink(NetworkLinkerSocketConnection link)
		{
			// Wait indefinitely for CollabXR object to spawn.
			// The Coroutine can be cancelled during this time.
			CollabObject toObject = FindCollabObject(link.toObject);
			while (toObject == null)
			{
				yield return null;
				//Debug.Log("...still attempting to load object for socket");
				toObject = FindCollabObject(link.toObject);
			}

			// Wait indefinitely for CollabXR sockets to load.
			// The Coroutine can be cancelled during this time.

			// TODO: I think this would be tons better as an event variable, but that requires other refactoring
			while (toObject != null && (toObject.sockets == null || toObject.sockets.Length < link.toSocketIndex))
			{
				yield return null;
				//Debug.Log("...waiting for object sockets to load");
			}
			if (toObject == null)
			{
				//Debug.Log("object destroyed before sockets were loaded");
				yield break; // Goal object was destroyed, exit coroutine
			}

			// FINALLY, sockets!
			SocketBase fromSocket = sockets[link.fromSocketIndex];
			SocketBase toSocket = toObject.sockets[link.toSocketIndex];

			// Form connection if possible
			if (!fromSocket.IsConnected(toSocket) && fromSocket.CanConnect(toSocket))
			{
				Debug.Log(string.Format("Created socket link {0}:{1} -> {2}:{3}", Id, link.fromSocketIndex, link.toObject, link.toSocketIndex));
				fromSocket.Connect(toSocket);
			}
			else
			{
				Debug.Log("unable to create socket link");
			}
		}

		/// <summary>
		/// When a socket is changed, and we ARE state authority, update socketLinks array to match.
		/// </summary>
		private void UpdateSocketLinks()
		{
			Debug.Log("Update Socket Links call " + HasStateAuthority.ToString());
			if (!HasStateAuthority)
			{
				return;
			}

			// TODO: we could instead bind individual events for each socket forming and losing connections,
			// instead of iterating over the entire array?

			// Create a new socket list from scratch
			List<NetworkLinkerSocketConnection> connectionList = new List<NetworkLinkerSocketConnection>();

			Debug.Log("UPDATING socket links.");
			for (int i = 0; i < sockets.Length; i++)
			{
				// Given our socket...
				SocketBase fromSocket = sockets[i];

				// For each connected socket it is connected TO...
				foreach (SocketBase toSocket in fromSocket.connections)
				{
					// Find the respective socket owner and CollabObject...
					NetworkObject toObject = toSocket.GetNetworkObject();
					CollabObject toCollabObject;
					if (toObject != null && toObject.transform.TryGetComponent(out toCollabObject))
					{
						// Get socket index for comparison
						int toSocketId = toCollabObject.FindSocketId(toSocket);
						connectionList.Add(
							new NetworkLinkerSocketConnection
							{
								fromSocketIndex = (ushort)i,
								toObject = toObject.Id,
								toSocketIndex = (ushort)toSocketId,
							}
						);
					}
				}
			}

			// Remove any connections that disappeared
			// Iterate backwards so enumeration does not fail due to change
			for (int i = socketLinks.Count - 1; i >= 0; i--)
			{
				NetworkLinkerSocketConnection link = socketLinks[i];
				if (!connectionList.Contains(link))
				{
					socketLinks.Remove(link);
				}
			}

			// Add any new socket links
			foreach (NetworkLinkerSocketConnection link in connectionList)
			{
				if (!socketLinks.Contains(link))
				{
					socketLinks.Add(link);
				}
			}

			Debug.Log(socketLinks);
		}

		private int FindSocketId(SocketBase socket)
		{
			for (int i = 0; i < sockets.Length; i++)
			{
				if (sockets[i] == socket)
				{
					return i;
				}
			}
			return -1;
		}

		/// <summary>
		/// Attempts to find a CollabObject using the given NetworkID.
		/// </summary>
		/// <param name="component"></param>
		/// <returns>The found CollabObject, or null otherwise</returns>
		public static CollabObject FindCollabObject(NetworkId searchForId)
		{
			NetworkObject obj;
			if (NetworkManager.Runner.TryFindObject(searchForId, out obj))
			{
				CollabObject collabObj;
				if (obj.TryGetComponent(out collabObj))
				{
					return collabObj;
				}
			}
			return null;
		}

		/// <summary>
		/// All collab objects spawn with a NetworkRigidbody.
		/// This enables the physics if the asset was uploaded with physics enabled.
		/// </summary>
		/// <returns>True if physics was enabled, false otherwise</returns>
		public bool InitializePhysics()
		{
			if (!TryGetComponent<NetworkRigidbody3D>(out var networkRigidbody))
			{
				return false;
			}

			// If the object has no rigidbody, it is not intended to be a physics object and we disable the NetworkRigidbody.
			if (!Data.prefab.TryGetComponent<Rigidbody>(out var rb))
			{
				Rigidbody misplaced = GetComponentInChildren<Rigidbody>(true);

				if (misplaced != null)
				{
					Debug.LogWarning($"[Physics] {name}: the Rigidbody on {misplaced.name} isn't networked, move it to the root.");
				}

				// this component was not added to the original CollabObject container, so I am removing it here for consistency.
				if (TryGetComponent<DespawnIfUnderThreshold>(out var despawn))
				{
					despawn.enabled = false;
				}

				networkRigidbody.RBIsKinematic = true;

				return false;
			}

			// If the object has a rigidbody, we enable the NetworkRigidbody and set its kinematic state to match the prefab's rigidbody.
			networkRigidbody.RBIsKinematic = rb.isKinematic;
			return !rb.isKinematic;
		}
	}
}
