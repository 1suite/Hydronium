namespace Hydronium.Fuzzer;

// One minimal snippet per construct in the Luau syntax guide and standard
// library, which random programs rarely reach: each must lower, optimize and
// re-emit.
//
// Absent because the pinned Loretta parser cannot parse them: `const` bindings
// and function attributes (`@native`).
internal static class Corpus
{
    public static IReadOnlyList<(string Name, string Source)> Snippets { get; } =
    [
        ("number_literals", """
            local hex = 0xFF
            local binary = 0b1010
            local separated = 1_048_576
            return hex + binary + separated
            """),

        ("string_escapes", """
            local hex = "\x41\x42"
            local unicode = "\u{48}\u{1F600}"
            local long = [==[a ]] b]==]
            local broken = "first \z
                   second"
            return hex .. unicode .. long .. broken
            """),

        ("string_interpolation", """
            local name = "world"
            local n = 21
            local text = `hello {name}, {n * 2}`
            local nested = `{`inner {n}`} outer`
            return text .. nested
            """),

        ("compound_assignment", """
            local n = 10
            local s = "a"
            local t = { x = 1, [2] = 3 }
            n += 1
            n -= 2
            n *= 3
            n /= 2
            n //= 2
            n %= 7
            n ^= 2
            s ..= "b"
            t.x += 5
            t[2] *= 2
            return n, s, t.x, t[2]
            """),

        ("floor_division", """
            local a = 7 // 2
            local b = -7 // 2
            local c = 7.5 // 2
            return a + b + c
            """),

        ("continue_statement", """
            local total = 0
            for i = 1, 10 do
                if i % 2 == 0 then
                    continue
                end
                total += i
            end
            local j = 0
            while j < 5 do
                j += 1
                if j == 3 then
                    continue
                end
                total += j
            end
            return total
            """),

        ("repeat_continue", """
            local i = 0
            local seen = 0
            repeat
                i += 1
                if i == 2 then
                    continue
                end
                seen += i
            until i >= 4
            return seen, i
            """),

        ("break_nested", """
            local found = 0
            for i = 1, 3 do
                for j = 1, 3 do
                    if i * j == 4 then
                        found = i * 10 + j
                        break
                    end
                end
                if found ~= 0 then
                    break
                end
            end
            return found
            """),

        ("if_expression", """
            local a = 5
            local b = 2
            local small = if a < b then a else b
            local graded = if a > 10 then "big" elseif a > 3 then "medium" else "small"
            local nested = if a > 0 then (if b > 0 then 1 else 2) else 3
            local called = math.max(if a > b then a else b, 0)
            local tabled = { value = if a > b then a else b, [1] = if b then 1 else 0 }
            return small, graded, nested, called, tabled.value, tabled[1]
            """),

        ("generalized_iteration", """
            local t = { 10, 20, 30, key = "value" }
            local sum = 0
            local keys = 0
            for i, v in t do
                if type(i) == "number" then
                    sum += v
                else
                    keys += 1
                end
            end
            for index, value in { "a", "b" } do
                sum += index
                keys += #value
            end
            return sum, keys
            """),

        ("numeric_for_step", """
            local down = 0
            for i = 10, 1, -3 do
                down += i
            end
            local up = 0
            for i = 1, 2, 0.5 do
                up += 1
            end
            local counter = 0
            for i = 1, 4 do
                counter = counter + i
                if counter > 5 then
                    break
                end
            end
            return down, up, counter, i
            """),

        ("type_annotations", """
            type Point = { x: number, y: number }
            type Handler = (number) -> string

            local function describe(point: Point): string
                return `{point.x},{point.y}`
            end

            local origin: Point = { x = 0, y = 1 }
            local widen: Handler = function(n: number): string
                return tostring(n)
            end
            local cast = (origin :: any).x
            return describe(origin) .. widen(cast :: number)
            """),

        ("export_type_declaration", """
            export type Point = { x: number, y: number }
            type Nested = { origin: Point, label: string? }
            type Alias = typeof(math.floor)

            local origin: Point = { x = 0, y = 1 }
            local holder: Nested = { origin = origin, label = nil }
            return holder.origin.x + math.max(holder.origin.y, -1)
            """),

        ("library_functions", """
            local numbers = { 4, 9, 16 }
            local roots = {}
            for index, value in numbers do
                roots[index] = math.sqrt(value)
            end
            local utf8Length = utf8.len("héllo")
            local bits = bit32.band(0b1100, 0b1010)
            local parsed = tonumber("42")
            local text = tostring(parsed)
            local kind = type(roots)
            return #roots, utf8Length, bits, text, kind, math.min(1, 2), math.floor(-1.5)
            """),

        ("functions_and_methods", """
            local t = { value = 7 }
            function t:get()
                return self.value
            end
            t.value = 9
            local function plain(a, b)
                return a + b
            end
            local anonymous = function(a)
                return a * 2
            end
            return t:get() + plain(1, 2) + anonymous(3)
            """),

        ("closures_and_upvalues", """
            local function counter()
                local n = 0
                return function()
                    n += 1
                    return n
                end
            end
            local first = counter()
            local second = counter()
            first()
            first()
            second()
            local shared = 0
            local function bump()
                shared += 1
                return shared
            end
            bump()
            return first(), second(), shared
            """),

        ("multiple_returns", """
            local function pair()
                return 1, 2
            end
            local a, b = pair()
            local c, d, e = pair(), 9
            local packed = table.pack(pair())
            local count = select("#", pair())
            return a, b, c, d, e, packed.n, count
            """),

        ("varargs", """
            local function sum(...)
                local total = 0
                for i = 1, select("#", ...) do
                    total += (select(i, ...))
                end
                return total
            end
            local function forward(...)
                return sum(...)
            end
            return forward(1, 2, 3)
            """),

        ("table_constructor", """
            local key = "dynamic"
            local t = {
                1,
                2,
                name = "mixed",
                [key] = 3,
                [1 + 1] = 4,
                nested = { a = { b = 5 } },
            }
            t.extra = { 6, 7 }
            return #t + t[key] + t.nested.a.b + #t.extra
            """),

        ("table_library", """
            local t = { 3, 1, 2 }
            table.insert(t, 4)
            table.insert(t, 1, 0)
            table.sort(t)
            local removed = table.remove(t)
            local joined = table.concat(t, ",")
            local copy = table.clone(t)
            local found = table.find(t, 2)
            return removed, joined, #copy, found
            """),

        ("string_library", """
            local s = "Hello World"
            local parts = string.split(s, " ")
            local upper = s:upper()
            local sub = s:sub(1, 5)
            local formatted = string.format("%s|%d|%.2f", sub, 42, 3.5)
            local replaced = string.gsub(s, "o", "0")
            local bytes = string.byte("A")
            local repeated = string.rep("ab", 2)
            return #parts, upper, formatted, replaced, bytes, repeated
            """),

        ("logical_ops", """
            local calls = 0
            local function bump()
                calls += 1
                return calls
            end
            local a = false and bump()
            local b = true or bump()
            local c = nil or bump()
            local d = not (a or b)
            return a, b, c, d, calls
            """),

        ("comparisons", """
            local values = { 1, 1.0, -1, 0, math.huge, -math.huge }
            local equal = values[1] == values[2]
            local ordered = values[1] < values[3] and values[3] <= values[4]
            local notEqual = values[5] ~= values[6]
            return equal, ordered, notEqual, values[1] // 0.5
            """),

        ("length_and_concat", """
            local t = { 1, 2, 3 }
            local s = "count=" .. #t .. " first=" .. t[1]
            local n = 1 .. 2
            local nested = ("a" .. ("b" .. "c"))
            return s, n, nested, #s
            """),

        ("error_handling", """
            local ok, message = pcall(function()
                error("boom")
            end)
            local function handler(err)
                return "handled: " .. tostring(err)
            end
            local ok2, result = xpcall(function()
                error({ code = 1 })
            end, handler)
            local asserted = assert(1 + 1, "math works")
            return ok, type(message), ok2, result, asserted
            """),

        ("while_conditions", """
            local i, j = 0, 10
            local steps = 0
            while i < j and steps < 5 do
                i += 1
                j -= 1
                steps += 1
            end
            while not (i >= j) do
                break
            end
            return i, j, steps
            """),

        ("recursion", """
            local function factorial(n)
                if n <= 1 then
                    return 1
                end
                return n * factorial(n - 1)
            end
            local function fib(n)
                if n < 2 then
                    return n
                end
                return fib(n - 1) + fib(n - 2)
            end
            return factorial(5), fib(7)
            """),

        ("upvalue_mutation", """
            local state = { count = 0 }
            local function record(step)
                state.count += step
                local function inner()
                    state.count += 1
                    return state.count
                end
                return inner
            end
            record(2)()
            record(3)()
            return state.count
            """),

        ("shadowing", """
            local x = 1
            do
                local x = x + 1
                x += 1
            end
            local y = 2
            if y > 1 then
                local y = y * 2
                y += 1
            end
            for i = 1, 2 do
                local i = i * 2
                x += i
            end
            return x, y
            """),

        ("do_block", """
            local value = 1
            do
                local scratch = value * 2
                value = scratch + 1
                do
                    local scratch = value * 2
                    value += scratch
                end
            end
            return value
            """),

        ("metatables", """
            local proto = { greet = function(self)
                return "hi " .. self.name
            end }
            local object = setmetatable({ name = "obj" }, { __index = proto })
            local indexed = object.greet(object)
            local added = setmetatable({ value = 1 }, { __add = function(a, b)
                return a.value + b
            end })
            return indexed, added + 2, getmetatable(added) ~= nil
            """),

        ("tail_call", """
            local function even(n)
                if n == 0 then
                    return true
                end
                return odd(n - 1)
            end
            function odd(n)
                if n == 0 then
                    return false
                end
                return even(n - 1)
            end
            return even(10)
            """),

        ("nested_loops_mixed", """
            local result = 0
            for i = 1, 3 do
                local j = 0
                repeat
                    j += 1
                    if j == 2 then
                        continue
                    end
                    while true do
                        result += i * j
                        break
                    end
                until j >= 2
                if i == 3 then
                    break
                end
            end
            return result
            """),

        ("realistic_mixed", """
            type Item = { name: string, weight: number }

            local function totalWeight(items: { Item }): number
                local total = 0
                for _, item in items do
                    total += item.weight
                end
                return total
            end

            local items: { Item } = {
                { name = "a", weight = 2 },
                { name = "b", weight = 3 },
            }

            local heaviest = items[1]
            for _, item in items do
                heaviest = if item.weight > heaviest.weight then item else heaviest
            end

            local labels = {}
            for index, item in items do
                labels[index] = `{item.name}:{item.weight}`
            end

            return totalWeight(items), heaviest.name, table.concat(labels, ",")
            """),
    ];
}