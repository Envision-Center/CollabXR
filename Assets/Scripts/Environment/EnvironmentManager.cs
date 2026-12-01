using System;
using System.Collections.Generic;
using CollabXR.ModExtras;
using CollabXR.VR;
using Fusion;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;
using CollabXR.ModPackager;
using CollabXR.ModPackager.EnvironmentExtras;
using CollabXR.ModLoader;
using Cysharp.Threading.Tasks;

namespace CollabXR.Environments
{
	/// <summary>
	/// Primary workflow:
	/// 1. LOCAL: A user requests to change env via env menu, populates RequestedEnvironmentState.
	/// 2. LOCAL: The user's EnvironmentManager attempts to claim authority.
	/// 3. NETWORKED: ChangeEnvironmentWithAuthority sets a networked flag (to prevent env changes while one is in progress).
	/// 4. NETWORKED: It also sets NetworkedEnvironmentState with the request, which triggers OnSelectionChanged for every client.
	/// 5. LOCAL: If the environment was changed, LoadEnvironmentSceneLocal, otherwise just Teleport
	/// 6. LOCAL ASYNC: LoadEnvironmentSceneLocal checks inputs, loads mod (if applicable), and loads scene additively.
	/// 7. LOCAL: OnSceneLoadComplete called after additive load, 
	/// </summary>
	public class EnvironmentManager : SingletonNetworkBehavior<EnvironmentManager>, IStateAuthorityChanged, IDespawned
	{
		///
		/// DATA STORAGE
		///

		/// <summary>
		/// Primary source of environment entry data
		/// </summary>
		EnvironmentLibrary environmentLibrary = new EnvironmentLibrary();
		
		/// <summary>
		/// Built-in environment data.
		/// </summary>
		[SerializeField] public EnvironmentData[] localEnvironmentData;
		[SerializeField] public EnvironmentData defaultEnvironmentEntry;


		///
		/// STATES
		///

		/// <summary>
		/// Holds the loaded scene and local teleport history.
		/// </summary>
		class CurrentEnvironmentState
		{
			public EnvironmentEntry activeEnvironmentEntry;
			public EnvironmentScene currentEnvInstance;
			public SceneReference sceneReference;
			public Matrix4x4 previousTeleportMatrix = Matrix4x4.identity;
			public void SetState(EnvironmentEntry entry, EnvironmentScene sceneScript, SceneReference scene)
			{
				activeEnvironmentEntry = entry;
				currentEnvInstance = sceneScript;
				sceneReference = scene;
			}
		}
		private CurrentEnvironmentState currState = new CurrentEnvironmentState();
		public EnvironmentScene GetCurrentEnvInstance()
		{
			return currState.currentEnvInstance;
		}


		/// <summary>
		/// Holds the requested environment state.
		/// </summary>
		class RequestedEnvironmentState
		{
			public EnvironmentEntry requestedEnvironmentEntry;
			public int requestedTeleportIndex;
			public void SetRequest(EnvironmentEntry entry, int teleportIndex)
			{
				requestedEnvironmentEntry = entry;
				requestedTeleportIndex = teleportIndex;
			}
		}
		private RequestedEnvironmentState request = new RequestedEnvironmentState();


		/// <summary>
		/// Holds the networked state of the environment.
		/// Primarily used to dispatch environment/teleport change requests, so
		/// that every client calls OnSelectionChanged.
		/// </summary>
		struct NetworkedEnvironmentState : INetworkStruct
		{
			public Guid currentEnvironmentGuid;
			public int currentTeleportIndex;
		}
		[Networked, OnChangedRender(nameof(HandleNetworkedEnvironmentChange))]
		NetworkedEnvironmentState networkedState { get; set; }


		///
		/// FLAGS
		/// 

		private bool loadingScene;
		private bool disconnected;

		///
		/// EVENTS
		/// 

		public UnityEvent OnEnvironmentLoadComplete;
		public event Action OnEnvironmentLibraryChanged;
		public IReadOnlyList<EnvironmentCategory> EnvironmentCategories
		{
			get
			{
				return environmentLibrary.categories;
			}
		}
		private static bool IsSameScene(EnvironmentEntry first, EnvironmentEntry second)
		{
			return first != null && second != null &&
				first.assetGUID == second.assetGUID &&
				first.scenePath == second.scenePath;
		}

		/// <summary>
		/// Builds built-in entries, selects the default for a new room, and passes
		/// the resolved room entry to the local scene loader.
		/// </summary>
		public override void Spawned()
		{
			base.Spawned();
			ResetEnvironmentLibrary();
			
			// if we're the first to join a new room, spawn the default environments
			bool newRoom = networkedState.currentEnvironmentGuid == Guid.Empty;
			if (Object.HasStateAuthority && newRoom)
			{
				ChangeEnvironmentWithAuthority(environmentLibrary.defaultEnvironmentEntry, 0);
			}
			LoadEnvironmentSceneLocal(environmentLibrary.GetEntry(networkedState.currentEnvironmentGuid));
		}

		/// <summary>
		/// Spawns the supplied environment objects through this manager's network runner.
		/// </summary>
		/// <param name="objs">The scene's networked object prefabs to spawn.</param>
		private void SpawnNetworkedObjects(List<GameObject> objs)
		{
			foreach (GameObject obj in objs)
			{
				Runner.Spawn(obj, new Vector3(0, 0, 0), Quaternion.identity);
			}
		}

		/// <summary>
		/// Moves the supplied rig to a scene teleport while preserving its offset
		/// from the previous teleport. Updates the manager's teleport history.
		/// </summary>
		/// <param name="scene"></param>
		/// <param name="teleportIndex"></param>
		private void Teleport(EnvironmentScene scene, int teleportIndex)
		{
			if (scene == null || teleportIndex < 0 || teleportIndex >= scene.teleports.Length)
			{
				return;
			}
			Debug.Log($"Teleporting to {teleportIndex} in {scene.name}");

			Transform t = scene.teleports[teleportIndex].transform;
			Transform playerT = HardwareRig.Instance.root;

			Matrix4x4 localToPrevious = currState.previousTeleportMatrix.inverse * playerT.localToWorldMatrix;
			Matrix4x4 newMat = t.localToWorldMatrix * localToPrevious;

			playerT.SetPositionAndRotation(newMat.GetPosition(), newMat.rotation);

			currState.previousTeleportMatrix = t.localToWorldMatrix;
		}

		/// <summary>
		/// Loads a changed environment on each client, or applies a changed teleport index.
		/// </summary>
		private void HandleNetworkedEnvironmentChange()
		{
			if (disconnected || loadingScene || Object == null || !Object.IsValid)
			{
				return;
			}

			EnvironmentEntry entry = environmentLibrary.GetEntry(networkedState.currentEnvironmentGuid);
			if (entry == null)
			{
				return;
			}
			if (currState.currentEnvInstance == null || !IsSameScene(currState.activeEnvironmentEntry, entry))
			{
				LoadEnvironmentSceneLocal(entry);
				// OnSceneLoadComplete eventually calls Teleport as well, once the environment is loaded
				return;
			}
			Teleport(currState.currentEnvInstance, networkedState.currentTeleportIndex);
		}

		/// <summary>
		/// Validates an environment and requests for ModManager to load the appropriate Mod Asset Bundle
		/// from a remote repository.
		/// Returns the appropriate SceneReference on success, or null if something went wrong.
		/// </summary>
		/// <param name="entry"></param>
		/// <returns></returns>
		private async UniTask<SceneReference> LoadModForEnvironment(EnvironmentEntry entry)
		{
			try
			{
				if (entry.modGUID == Guid.Empty)
				{
					throw new Exception("Selected environment has no GUID.");
				}
				if (!entry.availableOnThisPlatform)
				{
					throw new InvalidOperationException("Selected environment is unavailable on this platform.");
				}
				return await ModManager.LoadSceneAsset(entry.modGUID, entry.assetGUID);
			}
			catch (Exception exception)
			{
				Debug.LogError($"Failed to prepare environment scene: {exception}");
				return null;
			}
		}

		/// <summary>
		/// Given an Environment Entry from the bundle, tries to load the environment scene into the current room.
		/// 
		/// Calls OnSceneLoadComplete on additive scene load completion.
		/// 
		/// There are 4 fail cases:
		/// 1. One of the required input checks fail.
		/// 2. A remote environment load is unsuccessful.
		/// 3. The client disconnects during the remote environment load.
		/// 4. Loading the scene additively via SceneManager goes wrong for some reason.
		/// 
		/// Note that these fail cases are "local," not for the whole room.
		/// This task is ran on every client currently in the room, so success/failure
		/// at this point is entirely based on local conditions, like disconnecting from a room
		/// or losing internet connection.
		/// </summary>
		/// <param name="entry"></param>
		private async void LoadEnvironmentSceneLocal(EnvironmentEntry entry)
		{

			/// REQUIRED CHECKS
			/// ----------------------------------------------

			if (disconnected || loadingScene || entry == null)
			{
				return;
			}

			if (currState.currentEnvInstance != null && 
				IsSameScene(currState.activeEnvironmentEntry, entry))
			{
				// just run the teleport if the environment hasn't changed
				Teleport(currState.currentEnvInstance, networkedState.currentTeleportIndex);
				return;
			}

			loadingScene = true;
			
			/// LOAD RELEVANT MOD FOR TARGET ENVIRONMENT
			/// -----------------------------------------------

			SceneReference reference = null;
			string path = entry.scenePath;
			if (!entry.isBuiltIn)
			{
				reference = await LoadModForEnvironment(entry);
				if (reference == null)
				{
					// FAIL CASE: reference for remote environment not found after loading
					FinishLocalLoad(entry.assetGUID).Forget();

					return;
				}
				path = reference.Path;
			}
			if (disconnected || Object == null || !Object.IsValid)
			{
				// FAIL CASE: client has disconnected from the room while a LoadModForEnvironment task was in progress
				FinishLocalLoad(entry.assetGUID, reference: reference).Forget();
				return;
			}
			if (entry.assetGUID != networkedState.currentEnvironmentGuid)
			{
				// FAIL CASE: networkedState changed during the load task
				FinishLocalLoad(entry.assetGUID, reference: reference).Forget();
				return;
			}

			/// LOAD THE SELECTED SCENE
			/// ---------------------------

			Debug.Log($"Initializing loading of: {path}");
			try
			{
				AsyncOperation sceneLoadOperation = SceneManager.LoadSceneAsync(path, LoadSceneMode.Additive);	
				sceneLoadOperation.completed += (e) =>
				{
					OnSceneLoadComplete(entry, SceneManager.GetSceneByPath(path), reference);
				};
			}
			catch (Exception exception)
			{
				// FAIL CASE: just in case the scene load fails so we can clean up all the flags and references we've created
				// but won't end up using due to the load failing

				Debug.LogError($"Failed to load environment scene at {path}: {exception}");
				FinishLocalLoad(entry.assetGUID, reference: reference).Forget();
				return;
			}
		}

		/// <summary>
		/// Detaches the current environment and releases its mod reference after unloading.
		/// Marks this client disconnected to clean up any LoadEnvironmentSceneLocal tasks that are in-progress.
		/// </summary>
		public void DisconnectFromEnvironment()
		{
			disconnected = true;
			
			Scene scene = currState.currentEnvInstance != null
				? currState.currentEnvInstance.gameObject.scene
				: default;			
			
			if (currState.activeEnvironmentEntry != null)
			{
				PassthroughManager.Instance.SetSkyboxOnInPassthrough(false);
			}
			UnloadSceneAndRelease(scene, currState.sceneReference).Forget();

			currState.activeEnvironmentEntry = null;
			currState.currentEnvInstance = null;
			currState.sceneReference = null;
		}

		/// <summary>
		/// 
		/// </summary>
		/// <param name="entry"></param>
		/// <param name="loadedScene"></param>
		/// <param name="reference"></param>
		private void OnSceneLoadComplete(EnvironmentEntry entry, Scene loadedScene, SceneReference reference)
		{
			bool activated = false; // local flag to let 

			if (disconnected || Object == null || !Object.IsValid ||
				entry.assetGUID != networkedState.currentEnvironmentGuid)
			{
				FinishLocalLoad(entry.assetGUID, loadedScene, reference).Forget();
				return;
			}
			if (!loadedScene.IsValid())
			{
				Debug.LogError($"Failed to find loaded environment scene at {entry.scenePath}.");
				FinishLocalLoad(entry.assetGUID, loadedScene, reference).Forget();
				return;
			}

			// initialize depth masks for all root gameobjects
			
			GameObject[] newSceneRootObjects = loadedScene.GetRootGameObjects();
			foreach (GameObject obj in newSceneRootObjects)
			{
				foreach (DepthMask mask in obj.GetComponentsInChildren<DepthMask>())
				{
					PassthroughManager.Instance.AddDepthMask(mask);
				}
			}

			// ensure the EnvironmentScene script exists in the newly loaded scene

			EnvironmentScene sceneScript = null;
			foreach (GameObject root in newSceneRootObjects)
			{
				sceneScript = root.GetComponentInChildren<EnvironmentScene>();
				if (sceneScript != null)
				{
					break;
				}
			}
			if (sceneScript == null)
			{
				Debug.LogError("Failed to find EnvironmentScene in loaded scene.");
				FinishLocalLoad(entry.assetGUID, loadedScene, reference).Forget();
				return;
			}

			Scene previousScene = currState.currentEnvInstance != null ? currState.currentEnvInstance.gameObject.scene : default;
			SceneReference previousReference = currState.sceneReference;

			// switch scenes

			SceneManager.SetActiveScene(loadedScene);
			currState.SetState(entry, sceneScript, reference);
			if (sceneScript.environmentData != null && sceneScript.environmentData.networkObjects.objects != null &&
				sceneScript.environmentData.networkObjects.objects.Count > 0)
			{
				Debug.Log("EnvironmentManager: Spawning networked objects");
				SpawnNetworkedObjects(sceneScript.environmentData.networkObjects.objects);
			}
			UnloadSceneAndRelease(previousScene, previousReference).Forget();

			// configure passthrough manager with scene settings

			Debug.Log($"EnvironmentManager: Setting skybox in passthrough to {sceneScript.skyboxOnInPassthrough}");
			PassthroughManager.Instance.SetSkyboxOnInPassthrough(sceneScript.skyboxOnInPassthrough);
			PassthroughManager.Instance.TriggerScenePassthroughEvents();
			
			// teleport user to proper location

			if (!disconnected && Object != null && Object.IsValid &&
				entry.assetGUID == networkedState.currentEnvironmentGuid)
			{
				Teleport(sceneScript, networkedState.currentTeleportIndex);
			}
			FinishLocalLoad(entry.assetGUID).Forget();
			OnEnvironmentLoadComplete.Invoke();
		}

		/// <summary>
		/// Shared load completion handler for both successes and failures.
		/// 
		/// On success, only the environment GUID is passed so nothing gets unloaded and
		/// the only thing that happens is the loadingScene flag gets unset.
		/// 
		/// On failure, any scene that finished loading/partially loaded gets unloaded.
		/// If no scene was loaded during this failure, the behavior is identical to the success case.
		/// 
		/// In any case, if the networkedState has changed during this loadtask, we run back the environment loading
		/// </summary>
		/// <param name="environmentGuid">The environment whose load has finished or failed.</param>
		private async UniTask FinishLocalLoad(Guid environmentGuid, Scene scene = default, SceneReference reference = null)
		{
			try
			{
				await UnloadSceneAndRelease(scene, reference);
			}
			finally
			{
				loadingScene = false;

				// if everything is normal EXCEPT that our environment is outdated from the current EnvironmentGuid,
				// start up another environment load request
				if (!disconnected && Object != null && Object.IsValid && environmentGuid != networkedState.currentEnvironmentGuid)
				{
					HandleNetworkedEnvironmentChange();
				}
			}
		}

		/// <summary>
		/// Releases scene ownership only after Unity finishes unloading that scene.
		/// An async task is required for this since, once we finish unloading the scene from the game,
		/// we need to cleanup the ModManager scene reference.
		/// </summary>
		private static async UniTask UnloadSceneAndRelease(Scene scene, SceneReference reference)
		{
			if (scene.IsValid() && scene.isLoaded)
			{
				await SceneManager.UnloadSceneAsync(scene);
			}
			ModManager.ReleaseScene(reference);
		}

#region ENV MENU REQUEST LOGIC

		///
		/// ENV MENU REQUEST LOGIC
		///

		/// <summary>
		/// Primary starting point for teleporting to a new environment.
		/// 
		/// Validates a requested environment and teleport, then publishes the supplied
		/// selection or stores it while waiting for state authority.
		/// Rejects requests while this client is already loading a scene.
		/// </summary>
		/// <param name="entry">The current library entry to select, including the active scene.</param>
		/// <param name="teleportIndex">The teleport to apply in the selected environment.</param>
		public void RequestRoomEnvironmentChange(EnvironmentEntry entry, int teleportIndex)
		{
			if (disconnected || loadingScene)
			{
				// there's already something loading
				return;
			}
			if (entry == null || !Equals(environmentLibrary.GetEntry(entry.assetGUID), entry))
			{
				// the entry input is not a valid reference to an entry in environmentLibrary
				return;
			}
			if (teleportIndex < 0 || teleportIndex >= entry.teleports.Count)
			{
				// invalid teleport index for the requested entry
				return;
			}
			if (!entry.availableOnThisPlatform)
			{
				// entry doesn't work for the current platform
				return;
			}

			// once all checks pass, we can request authority to load the environment
			// 		- see StateAuthorityChanged() for next steps
			// once we have authority, we can 
			if (Object.HasStateAuthority)
			{
				ChangeEnvironmentWithAuthority(entry, teleportIndex);
			}
			else
			{
				request.SetRequest(entry, teleportIndex);
				Object.RequestStateAuthority();
			}
		}

		/// <summary>
		/// Assigns the complete networked selection with authority so Fusion replicates
		/// both values and dispatches the change. The active scene is set only after loading.
		/// </summary>
		/// <param name="entry">The validated environment entry to publish.</param>
		/// <param name="teleportIndex">The teleport to publish with the environment GUID.</param>
		private void ChangeEnvironmentWithAuthority(EnvironmentEntry entry, int teleportIndex)
		{
			// this causes networkedState to propatage across all clients
			networkedState = new NetworkedEnvironmentState
			{
				currentEnvironmentGuid = entry.assetGUID,
				currentTeleportIndex = teleportIndex
			};
			HandleNetworkedEnvironmentChange(); // redundant call, since networkedState update triggers OnSelectionChanged
		}

		/// <summary>
		/// Captures and clears the pending request when authority is granted, then
		/// passes both request inputs through the normal validation path.
		/// </summary>
		public void StateAuthorityChanged()
		{
			if (!Object.HasStateAuthority)
			{
				return;
			}
			if (request.requestedEnvironmentEntry != null)
			{
				EnvironmentEntry entry = request.requestedEnvironmentEntry;
				int teleportIndex = request.requestedTeleportIndex;

				request.requestedEnvironmentEntry = null;
				RequestRoomEnvironmentChange(entry, teleportIndex);
			}
		}

#endregion
#region CLEANUP LOGIC

		///
		/// CLEANUP LOGIC
		///

		protected override void OnDestroy()
		{
			base.OnDestroy();
			Debug.LogError($"Environment Manager has been destroyed!");
		}

		public override void Despawned(NetworkRunner runner, bool hasState)
		{
			base.Despawned(runner, hasState);
			Debug.LogError("Environment Manager has been despawned!", this);
		}

#endregion

#region DATA MANAGEMENT


		///
		/// NEW DATA STORE METHODS
		/// 

		/// <summary>
		/// Clears the pending request and library, then explicitly supplies the
		/// configured built-in data and default to the entry builder.
		/// </summary>
		public void ResetEnvironmentLibrary()
		{
			request.requestedEnvironmentEntry = null;
			environmentLibrary.ClearEnvironmentEntries();
			BuildEntriesFromLocalData(localEnvironmentData, defaultEnvironmentEntry);
		}

		public void AddEnvironmentEntry(Guid modGUID, Guid assetGUID, ModScene modScene, ModMetadata modMetadata, bool bundleExists)
		{
			EnvironmentEntry newEntry = new EnvironmentEntry();
			newEntry.InitializeFromRemoteMod(modGUID, assetGUID, modScene, modMetadata, bundleExists);
			Debug.Log($"Adding environment entry for mod {newEntry.modGUID} with asset {newEntry.assetGUID}");
			environmentLibrary.AddEnvironmentEntry(newEntry);
		}

		/// <summary>
		/// Notifies menu listeners after a library rebuild, even if the room entry is missing.
		/// Resolves the room GUID once and loads it even when no scene has loaded yet.
		/// Skips loading for this client if the entry is still missing after refresh.
		/// </summary>
		public void OnSimpleModLoaderRefresh()
		{
			OnEnvironmentLibraryChanged?.Invoke();
			if (Object == null || networkedState.currentEnvironmentGuid == Guid.Empty)
			{
				return;
			}

			EnvironmentEntry entry = environmentLibrary.GetEntry(networkedState.currentEnvironmentGuid);
			if (entry == null)
			{
				// Catastrophic failure, GUID is not found in the environment library.
				// Could be caused by a client not having the same repositories as the host.
				// Since environments are global, we can't just load the default environment.
				// TODO: Look into the possibility of falling back to a default environment ONLY FOR THIS CLIENT.
				Debug.LogError($"Environment {networkedState.currentEnvironmentGuid} was not found after the library refresh.");
				return;
			}

			if (currState.currentEnvInstance == null || !IsSameScene(currState.activeEnvironmentEntry, entry))
			{
				LoadEnvironmentSceneLocal(entry);
			}
		}

		/// <summary>
		/// Builds entries from the supplied built-in data and adds them to the owned library.
		/// Records the runtime entry corresponding to the supplied default data asset.
		/// </summary>
		/// <param name="source">The built-in environment data assets to process.</param>
		/// <param name="defaultData">The data asset whose runtime entry is the default.</param>
		private void BuildEntriesFromLocalData(EnvironmentData[] source, EnvironmentData defaultData)
		{
			foreach (EnvironmentData data in source)
			{
				if (data == null ||
					!Guid.TryParseExact(data.sceneGuid, "N", out Guid sceneGuid) || sceneGuid == Guid.Empty)
				{
					Debug.LogError($"Built-in environment {data?.name} has no valid scene GUID.");
					continue;
				}

				EnvironmentEntry newEntry = new EnvironmentEntry();
				newEntry.InitializeFromLocalData(data, sceneGuid);
				environmentLibrary.AddEnvironmentEntry(newEntry);
			
				if (data == defaultData)
				{
					environmentLibrary.defaultEnvironmentEntry = newEntry;
				}
			}
		}
#endregion

	}
}
