using HarmonyLib;
using RimWorld;
using Verse;

namespace BetterMedicine
{
    // 자가 치료가 허가 구역 밖에서 끊기는 바닐라 동작을 막는다.
    // JobDriver_TendPatient 는 대상 A(환자)에 FailOnDespawnedNullOrForbidden 을 건다. 자가 치료면 대상 A = 자기 자신이고,
    // Thing.IsForbidden(pawn) 은 대상이 선 칸이 허가 구역 밖이면 금지로 본다. 그래서 약을 가지러 가는 길이 구역 밖을 지나면
    // 한 칸 나가는 순간 job 이 실패 → SeekAllowedArea 가 구역 안으로 돌려보냄 → 다시 자가 치료 → 무한 왕복.
    // 폰이 자기 자신을 "금지된 물건"으로 볼 이유는 없으므로, 자기 자신에 대한 판정만 금지 아님으로 바꾼다.
    // (구역 밖으로 나가지 않게 하는 것은 SeekAllowedArea·길찾기 쪽이 칸 기준으로 따로 처리하므로 영향 없음)
    [HarmonyPatch(typeof(ForbidUtility), nameof(ForbidUtility.IsForbidden), new[] { typeof(Thing), typeof(Pawn) })]
    public static class Patch_SelfNeverForbiddenToSelf
    {
        public static void Postfix(Thing t, Pawn pawn, ref bool __result)
        {
            if (__result && pawn != null && ReferenceEquals(t, pawn))
                __result = false;
        }
    }
}
