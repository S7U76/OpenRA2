-- Thin Lua HUD mirror for Boot Camp 01: Basic Training (trn01t.map)
-- All Triggers, Teams, Scripts, AITriggers, Difficulty, and Win/Lose run in C# RA2CampaignEngine.

local player
local primaryObj

WorldLoaded = function()
	player = Player.GetPlayer("PlayerHouse")
	if not player then
		return
	end

	primaryObj = player.AddPrimaryObjective("Complete Basic Training objectives.")

	RA2Campaign.OnMissionEnded(function(won)
		if primaryObj then
			if won then
				player.MarkCompletedObjective(primaryObj)
			else
				player.MarkFailedObjective(primaryObj)
			end
		end
	end)
end
