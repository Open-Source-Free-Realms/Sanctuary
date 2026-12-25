local CombatBrain = require("CombatBrain")

registerCallback("think", CombatBrain.create({
    aggroRange = 15,
    dropRange = 30,
    leashRange = 200,
    attackRange = 2,
    attackRangeMargin = 0.5
}))
