---@alias Subtract<T,U> T - U
---@alias Combine<T,U> T + U
---@type Subtract<string|number,string>
local difference
---@type Combine<string,boolean>
local addition
---@generic T: table, U: table
---@param a T
---@param b U
---@return Merge<T,U>
local function extend(a,b) end
---@type { x: number, y: number }
local a = { x=1, y=2 }
---@type { y: string, z: boolean }
local b = { y='hello',z=true }
c=extend(a,b)
local left=c.x
local right=c.y
local extra=c.z
local direct=extend({x=1},{x='str'})
local field=direct.x
---@alias CycleA CycleB
---@alias CycleB CycleA
---@type CycleA
local cyc
local missing=cyc.field
---@class Entry
---@field x? integer
---@type Entry
local item={}
local has=item.x~=nil
local ok=has
if ok then
    observed=item.x
end
---@type string[]
local d={}
if #d==2 then
    beyond=d[3]
end
local predicate=item.x~=nil
if predicate then checked=item.x end
---@generic T
---@param inst any
---@param kind `T`
---@return TypeGuard<T>
local function guard(inst,kind) return true end
if guard(item.x,'string') then narrowed=item.x end
---@return { y: number } & { y:string }
local function impossible() end
local conflict=impossible().y
---@type table<string, integer>
local mapping
---@generic T:table,K,V
---@param t T
---@return fun(table: table<K,V>,index?:K):K,V
---@return T
local function ordered(t) end
for k,v in ordered(mapping) do key=k val=v end
---@alias Step (fun(tbl:any):(number,string))
---@type Step
local step={}
for i,j in step do index=i value=j end
---@class Iter
---@overload fun(tbl:any):(number,string)
---@type Iter
local iter={}
for i,j in iter do iterK=i iterV=j end
---@class Base
---@field foo string|number
---@field bar number
---@return {foo:string}
local function build() return {foo='a'} end
---@type Base
local dest
dest=build()
local assignedA=dest.foo
local assignedB=dest.bar
---@type integer?
local opt
---@return never
local function panic() error('no') end
if opt==nil then panic() end
local after=opt
---@class Foo
---@field existing string
---@type Foo
Foo={}
Foo.extra=1
---@type Foo
local other
A=other.extra
---@class Parent
---@field label? integer
---@class Child : Parent
---@field label integer
---@type Child
local child={label=1}
local labelkey ---@type 'label'
local literalkey='label'
lookup=child[labelkey]
lookup2=child[literalkey]
---@generic T,K
---@param target T
---@param k K
---@return std.RawGet<T,K>
local function read(target,k) end
local raw=read({name='a'},'name')
---@alias Eval<A,B> A - B
---@type Eval<integer|boolean,integer|boolean>
local gone
---@type Merge<{value:number},{value:string}>
local combined
local mergedValue=combined.value
local capture ---@type string?
if capture then local cb=function() captured=capture end end
---@class ClosureTest
---@field e fun(): never
---@field e fun(): never
local Test
function Test.e()
    return impossible().y
end
memberBottom=Test.e()
---@alias Recursive string | (Recursive[])
---@class Container
---@field recurse? Recursive
local ContainerApi={}
---@param container? Container
---@return Recursive
function ContainerApi.get(container)
    if container and container.recurse then
        return container.recurse
    end
    return ContainerApi.get(container)
end
---@type Container
local holder
if holder.recurse then guardedValue=holder.recurse end
local outsideGuard=holder.recurse
---@class MyClass
---@field event fun(a: string): string
---@field event fun(b: number): number
---@field f number
x = {}
local eventText=x.event('hello')
local eventNumber=x.event(123)
---@class Dispatcher<T>
---@field lookup fun(key:string): T
---@field lookup fun(key:integer): boolean
local dispatcher={}
---@type Dispatcher<number>
local dispatch
local byName=dispatch.lookup('test')
local byId=dispatch.lookup(2)
local annotatedTable={}
annotatedTable.a='hello'
---@type string|number
annotatedTable.a=1
annotatedRead=annotatedTable.a
