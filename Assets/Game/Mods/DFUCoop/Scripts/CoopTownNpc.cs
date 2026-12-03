using UnityEngine;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Entity;

namespace CoopMod
{
    // On a stand-in for another player's townsperson: moves it to where that player's game says the person is.
    public class CoopTownNpc : MonoBehaviour
    {
        const float SnapDistance = 8f;
        const float FollowSharpness = 8f;

        public uint Owner { get; private set; }
        public uint Id { get; private set; }

        // Removed on purpose; not a killing
        public bool Removing { get; set; }

        MobilePersonNPC npc;
        Vector3 targetPosition;
        bool hasTarget;

        public void Init(uint owner, uint id, MobilePersonNPC person)
        {
            Owner = owner;
            Id = id;
            npc = person;
            targetPosition = transform.position;
        }

        public void SetTarget(Vector3 position, float yaw, bool idle)
        {
            targetPosition = position;
            hasTarget = true;
            transform.rotation = Quaternion.Euler(0f, yaw, 0f);

            if (npc != null && npc.Asset != null && npc.Asset.IsIdle != idle)
                npc.Asset.IsIdle = idle;
        }

        void Update()
        {
            if (!hasTarget)
                return;

            Vector3 position = transform.position;
            if ((targetPosition - position).sqrMagnitude > SnapDistance * SnapDistance)
                transform.position = targetPosition;
            else
                transform.position = Vector3.Lerp(position, targetPosition, 1f - Mathf.Exp(-FollowSharpness * Time.deltaTime));
        }

        // DFU disables a townsperson when the player kills them
        void OnDisable()
        {
            if (Removing)
                return;

            DaggerfallEntityBehaviour behaviour = GetComponent<DaggerfallEntityBehaviour>();
            if (behaviour != null && behaviour.Entity != null && behaviour.Entity.CurrentHealth <= 0)
                CoopTownSync.ReportKill(this);
        }
    }
}
