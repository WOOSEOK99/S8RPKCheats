-- Default bonus; menu changes apply until the Lua mod is reloaded.
local bonus = 50

local function adjust(delta)
    bonus = math.max(0, math.min(250, bonus + delta))
    log(string.format("Night AP bonus: %d", bonus))
end

menu.add("in_game_edit", "야간 추가 행동력 +10", function()
    adjust(10)
end)

menu.add("in_game_edit", "야간 추가 행동력 -10", function()
    adjust(-10)
end)

events.on("mod_p_wind_night", function(e)
    if bonus == 0 then return end
    local player = game.player
    local before = player.action_points
    player.action_points = math.min(255, before + bonus)
    log(string.format("Night AP: %d -> %d (bonus %d)", before, player.action_points, bonus))
end)
