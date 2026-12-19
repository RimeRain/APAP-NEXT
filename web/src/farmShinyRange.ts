// The ranges the engine of the farm batch really uses, in metres. They mirror FarmSettings in
// src/Games/AzurPromilia/Farm/FarmMath.cs; a test keeps the two in step.
/** While flying, a combat point within this distance is engaged early. */
export const EARLY_ENGAGE_RADIUS_M = 48
/** After landing, the fight is kept within this distance of the combat point. */
export const FIGHT_LEASH_M = 28
