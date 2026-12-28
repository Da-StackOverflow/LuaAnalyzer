---@generic T, N
---@param n N
---@param ... T...
---@return std.Select<T..., N>
local function slice(n, ...) end
local second, third = slice(2, true, 10, 'end')
local last = slice(-1, true, 10, 'end')
local count = slice('#', true, 10, 'end')
local zero = slice(0, true, 10)
---@generic T
---@param input T
---@return std.Unpack<T>
local function expand(input) end
---@type [string,integer,boolean]
local triple
local a,b,c = expand(triple)
local x,y,z = expand({1,'two',true})
---@type string[]
local list
local first,more = expand(list)
---@return std.Unpack<[boolean,string,integer],2>
local function fixed() end
local left,right = fixed()
---@generic T
---@return std.Unpack<T>
local function typed() end
local explicitA,explicitB = typed--[[@<[string, number]>]]()
---@overload fun<T>(t: T): std.Unpack<T>
---@overload fun(t: number): number
local function overloaded(t) end
local oa,ob,oc = overloaded({1,2,3})
local outside = slice(99,true,1)
local negative = slice(-3,true,1)
local other = slice('other',true,1)
---@generic T, S
---@param t T
---@param s S
---@return std.Unpack<T,S>
local function from(t,s) end
local tailA,tailB=from(triple,2)
local past=from(triple,5)
local literalTail=from({1,2,3},2)
---@type table<integer,boolean>
local dict
local mapA,mapB=expand(dict)
---@class PackObj
---@field unpack (fun<T>(self: PackObj, t: T): std.Unpack<T>) | (fun(self: PackObj, t: number): number)
---@field dup fun(self: PackObj): std.Unpack<[self,self]>
local PackObj = {}
local methodA,methodB=PackObj:unpack({1,2})
local selfA,selfB=PackObj:dup()
---@generic T
---@param t T
---@return std.Unpack<T>
function PackObj:split(t) end
---@type PackObj
local instance = {}
local dotA,dotB=PackObj.split(instance,{1,2})
