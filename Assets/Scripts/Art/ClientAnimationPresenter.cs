using System.Collections;
using UnityEngine;
using XRFixIt.Story;
using XRFixIt.XR;

namespace XRFixIt.Art
{
    [DisallowMultipleComponent]
    public sealed class ClientAnimationPresenter : MonoBehaviour
    {
        [SerializeField] private Animator animator;
        [SerializeField] private StorySequenceController story;
        [SerializeField] private DialogueManager dialogue;
        [SerializeField] private AnimatedArtDoor roomDoor;
        [SerializeField] private float walkDuration = 2.2f;
        [SerializeField] private float transferDuration = 1.1f;
        [Header("Spatial Voice Audio")]
        [SerializeField] private AudioSource voiceAudioSource;
        [SerializeField] private float voiceMinDistance = 0.45f;
        [SerializeField] private float voiceMaxDistance = 9.0f;
        [SerializeField] private float voiceSpreadDegrees = 25f;
        [SerializeField] private float mouthUpOffsetMeters = 0.24f;
        [SerializeField] private float mouthForwardOffsetMeters = 0.10f;

        private ClientHandIK handIK;
        private Transform laptop;
        private Vector3 laptopDeskPosition;
        private Quaternion laptopDeskRotation;
        [SerializeField] private Transform insideDoorWaypoint;
        [SerializeField] private float doorOpeningDelay = .85f;
        private Vector3 entryPosition;
        private Quaternion entryRotation;
        private Coroutine sequence;
        private bool busy;
        private bool laptopAtDesk = true;
        private bool clientSpeaking;
        private Camera playerCamera;
        private Renderer[] laptopRenderers;

        /// <summary>3D spatial AudioSource attached to the client's mouth/head bone.</summary>
        public AudioSource VoiceAudioSource
        {
            get
            {
                EnsureVoiceAudioSource();
                return voiceAudioSource;
            }
        }

        private void Awake()
        {
            if (animator == null) animator = GetComponentInChildren<Animator>();
            if (story == null) story = FindAnyObjectByType<StorySequenceController>();
            if (dialogue == null) dialogue = FindAnyObjectByType<DialogueManager>();
            handIK = GetComponentInChildren<ClientHandIK>();
            playerCamera = Camera.main;
            var manager = FindAnyObjectByType<LaptopDisassemblyManager>();
            if (manager != null)
            {
                laptop = manager.transform;
                laptopRenderers = laptop.GetComponentsInChildren<Renderer>(true);
                laptopDeskPosition = laptop.position;
                laptopDeskRotation = laptop.rotation;
                if (handIK != null) handIK.SetCarryObject(laptop, transform);
            }
            entryPosition = transform.position;
            entryRotation = transform.rotation;
            EnsureVoiceAudioSource();
        }

        private void EnsureVoiceAudioSource()
        {
            if (voiceAudioSource != null)
            {
                ConfigureSpatialVoiceSource(voiceAudioSource);
                return;
            }

            if (animator == null) animator = GetComponentInChildren<Animator>();
            Transform headBone = animator != null && animator.isHuman
                ? animator.GetBoneTransform(HumanBodyBones.Head)
                : null;

            GameObject emitterGo = new GameObject("ClientMouthVoiceEmitter");
            if (headBone != null)
            {
                // Place in world space first, then parent with worldPositionStays=true so high FBX bone scale (~42.9x) never distorts the mouth offset.
                Vector3 mouthWorldPos = headBone.position
                    + headBone.up * mouthUpOffsetMeters
                    + headBone.forward * mouthForwardOffsetMeters;
                emitterGo.transform.SetPositionAndRotation(mouthWorldPos, headBone.rotation);
                emitterGo.transform.SetParent(headBone, true);
            }
            else
            {
                emitterGo.transform.SetParent(transform, false);
                emitterGo.transform.localPosition = new Vector3(0f, 1.48f, mouthForwardOffsetMeters);
            }

            voiceAudioSource = emitterGo.AddComponent<AudioSource>();
            ConfigureSpatialVoiceSource(voiceAudioSource);
        }

        private void ConfigureSpatialVoiceSource(AudioSource source)
        {
            if (source == null) return;
            source.playOnAwake = false;
            source.loop = false;
            source.spatialBlend = 1f;
            source.rolloffMode = AudioRolloffMode.Logarithmic;
            source.minDistance = Mathf.Max(0.1f, voiceMinDistance);
            source.maxDistance = Mathf.Max(source.minDistance + 0.5f, voiceMaxDistance);
            source.dopplerLevel = 0f;
            source.spread = voiceSpreadDegrees;
        }
        private void OnEnable()
        {
            if (story != null) story.OnPhaseChanged += PhaseChanged;
            if (dialogue != null) { dialogue.OnLineStarted += LineStarted; dialogue.OnSequenceCompleted += SequenceCompleted; }
        }
        private void OnDisable()
        {
            if (story != null) story.OnPhaseChanged -= PhaseChanged;
            if (dialogue != null) { dialogue.OnLineStarted -= LineStarted; dialogue.OnSequenceCompleted -= SequenceCompleted; }
            if (sequence != null) StopCoroutine(sequence);
            if (handIK != null) handIK.SetIdle();
            SetLaptopVisible(true);
            if (laptop != null && !laptopAtDesk) laptop.SetPositionAndRotation(laptopDeskPosition, laptopDeskRotation);
            busy = false;
        }
        private void Start() { if (story != null) PhaseChanged(story.CurrentPhase); else PlayIdle(); }
        private void PhaseChanged(StoryPhase phase)
        {
            switch (phase)
            {
                case StoryPhase.WakeUp:
                    CancelSequence(); RestoreDesk(); SetLaptopVisible(false); transform.SetPositionAndRotation(entryPosition, entryRotation); PlayIdle(); break;
                case StoryPhase.WaitingForDoor:
                    CancelSequence();
                    if (roomDoor != null) roomDoor.SetOpen(false);
                    if (handIK != null) handIK.SetIdle();
                    transform.SetPositionAndRotation(entryPosition, entryRotation);
                    SetLaptopVisible(true);
                    if (laptop != null) { PlaceInHands(); laptopAtDesk = false; }
                    PlayKnock(); break;
                case StoryPhase.ClientComplaint:
                    if (laptop != null) StartSequence(DeliverLaptop()); else PlayTalking(); break;
                case StoryPhase.WaitingAtDesk:
                case StoryPhase.Working:
                    if (!laptopAtDesk) { CancelSequence(); RestoreDesk(); }
                    if (!busy) PlayIdle(); break;
                case StoryPhase.Completed:
                    if (laptop != null) StartSequence(ReturnLaptop()); else PlayIdle(); break;
            }
        }
        private void LineStarted(DialogueLine line)
        {
            clientSpeaking = line != null && line.speakerName == "Klien";
            if (handIK != null) handIK.SetLookAtPlayer(clientSpeaking);
            if (!busy) { if (clientSpeaking) PlayTalking(); else PlayIdle(); }
        }
        private void SequenceCompleted()
        {
            clientSpeaking = false;
            if (handIK != null) handIK.SetLookAtPlayer(false);
            if (!busy) PlayIdle();
        }
        private void LateUpdate()
        {
            if (!clientSpeaking || busy) return;
            if (playerCamera == null) playerCamera = Camera.main;
            if (playerCamera == null) return;
            Vector3 direction = Vector3.ProjectOnPlane(playerCamera.transform.position - transform.position, Vector3.up);
            if (direction.sqrMagnitude > .01f)
                transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(direction), 180f * Time.deltaTime);
        }
        private void StartSequence(IEnumerator action) { CancelSequence(); sequence = StartCoroutine(action); }
        private void SetLaptopVisible(bool visible)
        {
            if (laptopRenderers == null) return;
            foreach (var item in laptopRenderers) if (item != null) item.forceRenderingOff = !visible;
        }
        private void CancelSequence() { if (sequence != null) StopCoroutine(sequence); sequence = null; busy = false; }
        private void RestoreDesk()
        {
            if (laptop != null) laptop.SetPositionAndRotation(laptopDeskPosition, laptopDeskRotation);
            laptopAtDesk = true; if (handIK != null) handIK.SetIdle();
        }
        private Vector3 HoldingPosition() => transform.position + transform.forward * .22f + Vector3.up * 1.02f;
        private void PlaceInHands() { laptop.SetPositionAndRotation(HoldingPosition(), laptopDeskRotation); }
        private Vector3 InsideDoorPosition() => insideDoorWaypoint != null ? insideDoorWaypoint.position : entryPosition + Vector3.right * .8f;
        private Vector3 DeskApproach() => new Vector3(laptopDeskPosition.x + .48f, entryPosition.y, laptopDeskPosition.z + .48f);
        private IEnumerator WalkTo(Vector3 destination, bool carrying)
        {
            Vector3 start = transform.position;
            Vector3 direction = Vector3.ProjectOnPlane(destination - start, Vector3.up);
            Quaternion initialRotation = transform.rotation;
            Quaternion targetRotation = direction.sqrMagnitude > .001f ? Quaternion.LookRotation(direction) : initialRotation;
            Play("Walk");
            for (float t = 0; t < walkDuration; t += Time.deltaTime)
            {
                float u = Mathf.SmoothStep(0, 1, t / walkDuration);
                transform.SetPositionAndRotation(Vector3.Lerp(start, destination, u), Quaternion.Slerp(initialRotation, targetRotation, Mathf.Clamp01(t / .55f)));
                if (carrying) PlaceInHands(); yield return null;
            }
            transform.SetPositionAndRotation(destination, targetRotation); if (carrying) PlaceInHands(); Play("Idle");
        }
        private IEnumerator MoveLaptop(Vector3 targetPosition, Quaternion targetRotation)
        {
            Vector3 from = laptop.position; Quaternion fromRotation = laptop.rotation;
            for (float t = 0; t < transferDuration; t += Time.deltaTime)
            {
                float u = Mathf.SmoothStep(0, 1, t / transferDuration);
                laptop.SetPositionAndRotation(Vector3.Lerp(from, targetPosition, u), Quaternion.Slerp(fromRotation, targetRotation, u));
                yield return null;
            }
            laptop.SetPositionAndRotation(targetPosition, targetRotation);
        }
        private IEnumerator DeliverLaptop()
        {
            busy = true; laptopAtDesk = false; if (handIK != null) handIK.SetCarry();
            PlaceInHands();
            yield return new WaitForSeconds(doorOpeningDelay);
            yield return WalkTo(InsideDoorPosition(), true);
            yield return WalkTo(DeskApproach(), true);
            yield return MoveLaptop(laptopDeskPosition, laptopDeskRotation);
            laptopAtDesk = true; if (handIK != null) handIK.SetIdle();
            yield return WalkTo(InsideDoorPosition(), false);
            busy = false;
            if (clientSpeaking && dialogue != null && dialogue.IsPlaying) PlayTalking(); else PlayIdle();
            while (story != null ? story.CurrentPhase == StoryPhase.ClientComplaint : (dialogue != null && dialogue.IsPlaying))
            {
                yield return null;
            }
            busy = true;
            yield return WalkTo(entryPosition, false);
            if (roomDoor != null) roomDoor.SetOpen(false);
            transform.rotation = entryRotation;
            busy = false; sequence = null; PlayIdle();
        }
        private IEnumerator ReturnLaptop()
        {
            busy = true; if (handIK != null) handIK.SetIdle();
            if (roomDoor != null) roomDoor.SetOpen(true);
            yield return new WaitForSeconds(doorOpeningDelay);
            yield return WalkTo(InsideDoorPosition(), false);
            yield return WalkTo(DeskApproach(), false);
            if (handIK != null) handIK.SetCarry();
            laptopAtDesk = false;
            yield return MoveLaptop(HoldingPosition(), laptopDeskRotation);
            yield return WalkTo(InsideDoorPosition(), true);
            yield return WalkTo(entryPosition, true);
            transform.rotation = entryRotation; PlaceInHands();
            if (roomDoor != null) roomDoor.SetOpen(false);
            busy = false; sequence = null; PlayIdle();
        }
        private void Play(string state) { if (animator != null && animator.runtimeAnimatorController != null) animator.CrossFadeInFixedTime(state, .18f); }
        public void PlayIdle() => Play("Idle");
        public void PlayTalking() => Play("Talking");
        public void PlayKnock() { Play("Idle"); if (handIK != null) handIK.SetKnock(); }
        public void PlayHandOver() { if (laptop != null) StartSequence(DeliverLaptop()); }
        public void PlayReceive() { if (laptop != null) StartSequence(ReturnLaptop()); }
    }
}
