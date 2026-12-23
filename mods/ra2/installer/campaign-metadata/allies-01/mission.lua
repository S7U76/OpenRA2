-- Thin Lua override layer for Allied Mission 01 (all01t.map: Operation: Lone Guardian)
-- Core Triggers, Teams, Scripts, AITriggers, Difficulty, and Win/Lose run in C# RA2CampaignEngine.
-- This thin script mirrors the 1.006 mission objectives into OpenRA's MissionObjectives HUD panel.

local player
local objDreadnoughts
local objFortBradley
local objSupplyBase
local objKeepTanya

WorldLoaded = function()
	player = Player.GetPlayer("PlayerHouse")
	if not player then
		return
	end

	-- Keep Tanya Alive is active from mission start (fails via 08B9B62C if Tanya dies)
	objKeepTanya = player.AddPrimaryObjective("Keep Tanya alive.")

	RA2Campaign.OnTriggerFired(function(triggerId, triggerName)
		-- 076E465C: Enable Objective 1 (Destroy all four Soviet Dreadnoughts)
		if triggerId == "076E465C" and not objDreadnoughts then
			objDreadnoughts = player.AddPrimaryObjective(RA2Campaign.GetCsfString("MISSION:All01a"))
		-- 07B92F3C: Objective 1 Complete
		elseif triggerId == "07B92F3C" and objDreadnoughts then
			player.MarkCompletedObjective(objDreadnoughts)
		-- 0874458C: Enable Objective 2 (Rendezvous with Fort Bradley)
		elseif triggerId == "0874458C" and not objFortBradley then
			objFortBradley = player.AddPrimaryObjective(RA2Campaign.GetCsfString("MISSION:All01b"))
		-- 096564CC: Change House 2a (Fort Bradley rendezvous complete)
		elseif triggerId == "096564CC" then
			if objFortBradley then
				player.MarkCompletedObjective(objFortBradley)
			end
		-- 08CD8C30: Enable Objective 3 (Destroy the Soviet Supply Base)
		elseif triggerId == "08CD8C30" and not objSupplyBase then
			objSupplyBase = player.AddPrimaryObjective(RA2Campaign.GetCsfString("MISSION:ALL01h"))
		-- 07506C5C: Enable Victory (All BadGuy1 buildings destroyed)
		elseif triggerId == "07506C5C" then
			if objSupplyBase then
				player.MarkCompletedObjective(objSupplyBase)
			end
			if objKeepTanya then
				player.MarkCompletedObjective(objKeepTanya)
			end
		-- 08B9B62C: Enable Failure (Tanya died)
		elseif triggerId == "08B9B62C" and objKeepTanya then
			player.MarkFailedObjective(objKeepTanya)
		end
	end)
end
