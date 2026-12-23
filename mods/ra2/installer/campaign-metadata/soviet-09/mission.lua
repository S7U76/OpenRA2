-- Thin Lua HUD mirror for Soviet Mission 09 (SOV09U.MAP: Operation: The Fox and the Hound)
-- All Triggers, Teams, Scripts, AITriggers, Difficulty, and Win/Lose run in C# RA2CampaignEngine.

local player
local primaryObj

WorldLoaded = function()
	player = Player.GetPlayer("Confederation")
	if not player then
		return
	end

	local brief = RA2Campaign.GetCsfString("LoadBrief:Sov09")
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
