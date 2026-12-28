---@type string|integer
local x
local before=x
---@cast x -integer
local result=x
---@type string?
local y
local z=y --[[@cast -?]]
local later=y
local z2=y --[[@cast string]]
---@type string
local val
---@cast val +boolean
local marker=1
val=true
---@class CastField
---@field value string
---@type CastField
local obj
---@cast obj.value +boolean
local field=obj.value
obj.value=true
