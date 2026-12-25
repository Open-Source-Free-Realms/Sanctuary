local CombatBrain = {}

function CombatBrain.create(settings)
    local state = "idle"
    local target = nil
    local states = {}

    local function goHome(npc)
        target = nil
        local home = npc.homePosition
        npc:moveTo(home.x, home.y, home.z)
        state = "goHome"
    end

    local function chase(npc, guid)
        target = guid
        npc:chase(guid)
        state = "chase"
    end

    local function lookForNewTarget(npc)
        local enemy = npc:getClosestPlayer(settings.aggroRange)

        if enemy then
            chase(npc, enemy)
        else
            goHome(npc)
        end
    end

    function states.idle(npc)
        local enemy = npc:getClosestPlayer(settings.aggroRange)

        if enemy then
            chase(npc, enemy)
        elseif settings.idle then
            settings.idle(npc)
        end
    end

    function states.chase(npc)
        local distance = npc:distanceTo(target)

        if distance == nil or distance > settings.dropRange then
            lookForNewTarget(npc)
        elseif npc.homeDistance > settings.leashRange then
            goHome(npc)
        elseif distance <= settings.attackRange then
            npc:stopMoving()
            state = "attack"
        end
    end

    function states.attack(npc)
        local distance = npc:distanceTo(target)

        if distance == nil then
            lookForNewTarget(npc)
        elseif npc.homeDistance > settings.leashRange then
            goHome(npc)
        elseif distance > settings.attackRange + settings.attackRangeMargin then
            chase(npc, target)
        elseif settings.attack then
            settings.attack(npc, target)
        end
    end

    function states.goHome(npc)
        if not npc.isMoving then
            state = "idle"
        end
    end

    return function(npc)
        local focus = npc.focus

        if focus and focus ~= target and state ~= "goHome" then
            chase(npc, focus)
        end

        states[state](npc)
    end
end

return CombatBrain
