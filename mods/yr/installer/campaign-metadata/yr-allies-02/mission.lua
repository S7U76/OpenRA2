-- Thin Lua HUD mirror for Allied 02: Operation: Hollywood and Vain (ALL02UMD.MAP)
-- All Triggers, Teams, Scripts, AITriggers, Difficulty, and Win/Lose run in C# RA2CampaignEngine.

local player
local primaryObj

WorldLoaded = function()
	player = Player.GetPlayer("PlayerHouse")
	if not player then
		return
	end

	local brief = RA2Campaign.GetCsfString("LoadBrief:ALL02md")
	if brief and brief ~= "" then
		primaryObj = player.AddPrimaryObjective(brief:gsub("\\n", " "))
	end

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
