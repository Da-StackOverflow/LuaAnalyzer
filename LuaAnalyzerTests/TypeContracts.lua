---@class Holder<T>

---@class StringHolder: Holder<string>

---@class NumberHolder: Holder<number>

---@class StringHolderWith<T>: Holder<string>

---@generic T
---@param a T
---@param b T
local function pair(a,b) end
---@type Holder<string>, NumberHolder
local first, second
pair(first,second)
---@type Holder<string>, StringHolderWith<table>
local goodA, goodB
pair(goodA,goodB)
---@type string, number, boolean
local label, size, enabled='ok',2,true
---@type integer[] & { n: integer }
local packed
---@generic V
---@param t V[]
---@return V
local function element(t)
    if #t >= 1 then return t[1] end
    error('empty sequence')
end
---@generic K,V
---@param t table<K,V>
---@return K,V
local function entry(t) error('fixture') end
local arrayElement=element(packed)
local packedKey,packedValue=entry(packed)
---@type [string,number]
local tuple
local tupleKey,tupleValue=entry(tuple)
---@type { [1]: string, [2]: number }
local structure=tuple
---@type [string, number
local recovered
local named={x=1,y='ok'}
local indexed={[1]='ok',[2]=1}
local capture=('hello'):match('.*')
---@type string, integer
local valid, wrong='ok',false
