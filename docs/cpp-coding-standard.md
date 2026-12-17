# C++ 编码规范

> 适用范围：仓库内所有 C++ 代码（后续引入的原生模块、适配器与工具）。
> 当前仓库默认技术栈为 .NET 11 / C# 15，尚无 C++ 代码；本规范在首次引入 C++ 代码时生效。
> 规范基线：C++23；样式基线：Google C++ Style（格式化以入库配置为准）。

## 规范用语

- **必须 / 禁止**：强制规则，评审与 CI 必须阻断。
- **应当**：默认遵守；偏离时必须在代码注释或模块 README 中说明理由。
- **建议 / 可以**：推荐做法，不作强制。

## 1. 目标与原则

1. **只使用可审查、可预测、可工具强制的 C++ 子集**。语法能力丰富不等于都要用，
   优先选择简单、直白、容易证明正确的写法。
2. **安全优先于技巧**：可读性与确定性优先于模板特化、编译期炫技和微小性能收益。
3. **禁止用未定义行为换性能**：性能优化必须先有基准数据，且不得削弱边界与合法性校验。
4. **靠工具强制，不靠自觉**：规范条目尽量落到编译器告警、静态分析、sanitizer 与 CI 门禁。
5. **规范来源**：安全与生命周期以 [C++ Core Guidelines](https://isocpp.github.io/CppCoreGuidelines/)
   为主轴；格式、命名与“保持简单”原则参考 [Google C++ Style Guide](https://google.github.io/styleguide/cppguide.html)；
   外部输入解析、整数溢出等高危规则参考 SEI CERT C++ 与 MISRA C++:2023。
   三者冲突时以本规范为准；本规范未覆盖处按 C++ Core Guidelines 处理。

## 2. 标准与编译器基线

- 统一使用 **C++23**（GCC/Clang：`-std=c++23`；MSVC：`/std:c++23`）。
- C++26 特性（如 `std::inplace_vector`、pack indexing、契约、静态反射）必须满足：
  1. 用特性测试宏（如 `__cpp_lib_inplace_vector`）做条件保护；
  2. 在模块 README 登记启用范围与最低编译器版本；
  3. 不得未经确认出现在公共头文件或跨模块接口中。
- 编译器告警一律视为错误（`-Werror` / `/WX`）。
- 引入首个 C++ 项目前，必须先更新 [平台架构与模块约定](architecture/overview.md)，
  写明目录、构建系统、产物、测试位置与模块边界；再创建代码与 CI。
- 同一模块内所有翻译单元必须使用一致的异常/RTTI 开关，禁止部分开启、部分关闭。

## 3. 目录、命名与格式

- 目录遵循仓库约定：源码放对应的 `src/` 模块目录，测试放 `src/Tests/`，性能门禁放
  `src/Benchmarks/`，文档放 `docs/`；C++ 项目的具体位置在架构文档中约定。
- 第三方 C/C++ SDK（如 CTP）只能出现在 `*.Adapters.*` 或对应的原生适配模块中，
  上层不得直接 `#include` 其头文件或接触其类型。
- 文件：头文件用 `.h`，实现文件用 `.cpp`；头文件必须自包含（包含自身所需依赖），
  并使用 `#pragma once`。
- 格式：`clang-format`（基线 `Google` 风格），配置文件入库；提交代码前必须格式化。
- 命名采用 Google 风格：
  - 类型（class/struct/enum/enum class/using）：`PascalCase`
  - 函数、局部变量、命名空间：`snake_case`
  - 类数据成员：`snake_case_`（尾下划线）
  - 编译期常量：`kPascalCase`
  - 禁止用宏定义常量或函数；宏只用于条件编译或头文件保护
- 头文件中禁止 `using namespace`；禁止定义非 `inline` 函数或非 `inline` 全局对象
  （避免 ODR 与静态初始化顺序问题）。
- 公共 API 注释必须写明：所有权与生命周期、前置/后置条件、是否可能失败及错误含义、
  线程安全与回调线程语义、是否分配内存。注释使用中文。

## 4. 安全子集（核心规则）

### 4.1 内存与所有权

- 必须使用 RAII 管理资源；禁止 `new`、`delete`、`malloc`、`free`、`realloc`
  以及裸数组 (`new[]`/`delete[]`)。例外只允许出现在第 6 节所述隔离边界模块中。
- 拥有关系用值语义、`std::unique_ptr` 或标准容器表达；默认禁止 `std::shared_ptr`，
  确需共享所有权时必须说明理由，且不得在热路径拷贝。
- 非拥有视图统一用 `std::span`（连续内存）与 `std::string_view`（字符串），
  并在注释中写明生命周期；**禁止**返回指向局部变量或临时对象的视图，
  **禁止**把 `string_view`/`span` 保存在生命周期更长的对象中除非已证明来源存活。
- 裸指针与引用只作为非拥有观察者（函数参数/成员），生命周期由调用方或文档保证；
  禁止用裸指针表达所有权转移。
- 禁止指针算术与 `void*` 转换（隔离边界模块除外）；数组使用 `std::array`、
  `std::vector`、`std::span`。
- 禁止用 `memcpy`/`memset` 复制或构造非平凡类型；字节级序列化只对 trivially copyable
  类型使用 `std::bit_cast`/`memcpy`。

### 4.2 类型与转换

- 枚举一律使用 `enum class`（必要时指定底层类型）；单参数构造函数必须 `explicit`，
  除非有意允许隐式转换并注释说明。
- 类型转换只允许 `static_cast`；禁止 C 风格强转；`reinterpret_cast` 与 `const_cast`
  只允许出现在隔离边界模块中，并附行内理由。
- 网络/磁盘/协议字节的解析用 `std::bit_cast` 或 `memcpy` 到明确类型的变量后读取；
  **禁止**通过 `reinterpret_cast` 解引用强转指针来读报文。
- 禁止隐式窄化与有符号/无符号混用；编译开启 `-Wconversion`、
  `-Wsign-conversion`（MSVC：`/W4` 及以上）。整数运算可能越界时先做范围检查
  （如 `std::in_range`）再转换。
- 协议与二进制字段使用固定宽度类型（`std::int32_t`、`std::uint64_t` 等），
  字节序转换显式写出，不依赖主机字节序。
- 使用 `auto` 时注意代理类型与表达式模板（如 `std::vector<bool>`、迭代器辅助对象）：
  需要具体类型时显式写出或用 `auto&&`；不得用 `auto` 隐藏所有权语义。
- 禁止依赖不明确的求值顺序或带副作用的超载运算符组合。

### 4.3 未定义行为零容忍

- 禁止以下行为：有符号整数溢出、数组越界、空指针解引用、未初始化读取、
  悬垂引用/迭代器、use-after-move、违反严格别名、移位位数越界、除零、
  数据竞争、访问非法枚举值。
- 外部输入（行情、网络、文件、CTP 回调、命令行参数）一律视为不可信数据，
  必须先做长度与取值校验再参与计算。
- 数值解析使用 `std::from_chars`/`std::strtod` 的受控封装；禁止 `atoi`、`atof`、
  `sscanf`、`gets` 等无边界检查或错误信息丢失的 C 函数。
- 对 `std::array`/`std::vector` 使用 `operator[]` 仅限已证明下标在范围内；
  否则用 `.at()` 或显式检查。
- 禁止使用已移动（moved-from）对象的内容；禁止对 `const` 对象调用 `std::move`
  并期望真正移动。
- 禁止 `goto`、`setjmp`/`longjmp`、`register`；`volatile` 只用于内存映射 I/O
  等真实易变存储，不得用于线程同步。

### 4.4 错误处理

- 错误处理统一使用 **`std::expected<T, E>` 或明确的状态码**（C++23）；
  错误类型必须是可枚举、可比较的明确类型，禁止用裸 `int` 或字符串充当错误码。
- 默认关闭异常与 RTTI；GCC/Clang 使用 `-fno-exceptions -fno-rtti`，MSVC 使用 `/GR-`
  并遵循团队选定的无异常构建模型。确需启用异常的模块必须在模块 README 登记为
  “规范例外”，且：
  - 异常只能出现在内部实现，必须在边界（公共 API、C ABI、线程入口、回调）捕获
    并转换为 `std::expected`/状态码；
  - 禁止异常跨越 C ABI、线程或第三方回调边界；
  - 析构函数必须 `noexcept` 且不得抛出；
  - 移动构造、移动赋值、`swap` 应标记 `noexcept`。
- 禁止忽略 `[[nodiscard]]` 返回值；`std::expected` 的每个使用点必须处理成功与失败分支；
  禁止空的 `catch (...)`。
- 优先设计不可失败的构造；可能失败的初始化用工厂函数返回 `std::expected` 或
  `std::optional`。
- 内部不变量用 `assert`（或 C++26 `contract_assert`）检查；断言不得用于处理
  外部输入错误，不得包含副作用。
- `const`、`constexpr` 能加尽加；只读参数用 `const&` 或按值传递；返回错误可忽略的值
  标记 `[[nodiscard]]`。

### 4.5 并发

- 默认禁止共享可变状态；线程间通过消息、队列或不可变共享数据协作。
- 禁止 detached 线程（`std::thread::detach`）；使用 `std::jthread` + `std::stop_token`
  或显式 `join`；线程与回调生命周期由所有者统一管理。
- 原子操作默认使用 `std::memory_order_seq_cst`；使用 `relaxed`/`acquire`/`release`
  必须注释说明同步对象与推理，并经过评审。禁止用 `volatile`、普通变量或
  “碰巧能工作”的做法做线程同步。
- 锁范围最小化；禁止持锁执行回调、I/O 或调用外部代码；多把锁必须有固定获取顺序；
  禁止在热路径加锁。
- 无锁结构（SPSC 队列等）只能放在独立小模块中，必须有压力测试与 TSan 验证，
  并在注释中写明内存序依据。
- 所有回调的线程归属必须写入 API 注释；禁止在析构过程中触发外部回调。
- 并发代码必须在 CI 中运行 ThreadSanitizer。

### 4.6 模板、泛型与继承

- 模板参数使用 concepts 约束；模板只用于真正需要复用的地方，公共 API 保持窄接口。
- 控制模板递归深度与编译期计算规模；优先标准算法、`std::ranges` 与 `std::span`，
  而不是手写循环和模板元编程。
- 继承只用于接口多态或稳定抽象（`virtual` + `override`，基类析构为
  `virtual` 或 `protected` 非虚）；优先组合。除纯接口外避免多重继承。
- RTTI 默认关闭，禁止依赖 `dynamic_cast`/`typeid` 做业务分发；需要变体类型时优先
  `std::variant` + `std::visit` 或 tagged union（手写 discriminated union 需谨慎并测试）。
- 禁止在公共头文件中暴露模板实现细节、第三方类型和大写宏。

### 4.7 标准库与通用习惯

- 容器默认选 `std::vector`、`std::array`、`std::string`、`std::string_view`；
  固定小容量优先 `std::array`（编译器支持后可用 `std::inplace_vector`）；
  频繁查找的有序映射可选用 `std::flat_map`/`std::flat_set`。
- 慎用 `std::vector<bool>`（代理引用）；位集合用 `std::bitset` 或 `std::uint8_t` 数组。
- 禁止 `std::endl`；禁止 iostream 进入热路径；日志与指标通过统一设施输出。
- 禁止全局可变状态与静态局部变量的隐式跨线程共享；常量用 `constexpr`。
- 禁止在头文件 `using namespace`；源文件不建议 `using namespace std;`，
  可局部 `using` 限定作用域。
- 优先 C++ 标准头文件（`<cstdint>`、`<cstring>` 等），不使用 `<stdint.h>` 等 C 兼容头。
- 所有资源句柄、文件、socket、线程、锁都通过 RAII 封装类型管理；禁止手动成对
  open/close、lock/unlock 散落在业务逻辑中。

## 5. 热路径附加规则

**热路径**指行情回调处理、编解码、聚合计算、风控判定、下单路径等对延迟/吞吐敏感的代码。
热路径代码除第 4 节外还必须满足：

- 初始化/预热完成后**禁止堆分配与释放**，包括隐式分配：`std::string` 拼接、
  `std::function`、`std::shared_ptr` 拷贝、容器扩容、`std::vector` 按值返回增长等。
  缓冲、容器容量、对象池必须在启动阶段预分配。
- 禁止异常、RTTI、锁、系统调用、同步日志、iostream 与格式化输出。
- 禁止在热路径做字符串格式化与日志组装；使用异步/无锁的诊断队列。
- 数据结构优先连续内存（`std::span`、`std::array`、SoA 布局）；注意伪共享，
  确需缓存行对齐时显式标注并测量。
- 动态派发（虚函数）在热路径需有基准数据支撑；优先静态分派、模板与 `std::variant`。
- 任何性能优化必须配套 `src/Benchmarks/` 中的基准测量并记录前后数据；禁止以删除
  校验、关闭断言或引入未定义行为换取性能。
- 性能门禁失败（退出码非 0）不得合并。

## 6. 边界隔离与第三方 SDK

- 将系统调用、硬件访问、第三方 C API（如 CTP/ThostFtdc）以及所有无法安全检查的
  操作集中到少量 **unsafe 叶模块**（通常是 `*.Adapters.*` 或专用 `*.Native` 目录）。
- 每个 unsafe 叶模块顶部必须有文件注释，记录：允许的“不安全”操作清单、
  为什么无法避免、对上层暴露的安全接口、审计负责人与评审日期。
- 上层代码禁止 include 第三方原生头文件、禁止出现第三方类型（大写 C 宏、回调结构体），
  通过自有强类型接口转换；需要隐藏实现时使用 Pimpl 或不透明句柄。
- 第三方回调中收到的一切指针/引用必须立即复制到自有类型并校验字段；禁止把第三方
  指针或引用带出其生命周期。
- 凭据（如 `SIMNOW_*` 环境变量）只能从环境读取，禁止写入配置、日志、仓库或注释。
- 所有 lint 抑制与规范豁免必须附理由和负责人，例如
  `// NOLINT(bugprone-...): 理由 — 负责人/日期`；禁止无理由批量抑制或全局关闭规则。

## 7. 工具链与 CI 强制

- **编译告警**：GCC/Clang 使用 `-Wall -Wextra -Wpedantic -Wconversion -Wshadow -Werror`；
  MSVC 使用 `/W4 /permissive- /sdl /WX`。新增告警规则先在 CI 试运行再启用。
- **静态分析**：`clang-tidy` 启用 `bugprone-*`、`cert-*`、`cppcoreguidelines-*`、
  `hicpp-*`、`performance-*`、`modernize-*` 等类别，配置文件入库；公共头文件的
  告警不得被忽略。
- **运行时检查**：CI 矩阵运行 ASan + UBSan；并发代码运行 TSan；条件允许时运行 MSan；
  调试/测试构建启用标准库断言与硬化（libstdc++ `-D_GLIBCXX_ASSERTIONS`、
  libc++ hardening、MSVC `/GS` 与相关选项）。Sanitizer 构建仅用于验证，不发布。
- **测试**：单元测试覆盖边界条件与不变量；解析、序列化、协议、行情解码代码必须提供
  fuzz 目标（libFuzzer 风格）并在 CI 运行短时回归；黄金样本修改必须在提交说明中
  说明原因；并发模块提供压力测试。
- **性能**：热路径改动必须运行对应基准，结果记录在提交说明或评审记录中。
- **质量门禁**：新增 C++ 项目必须接入 CI，0 警告 0 错误、全量测试通过、基准通过后
  才允许合并；相关命令在模块 README 中给出。

## 8. 例外与变更流程

- 规范例外必须在模块 README 的“C++ 规范例外”小节登记：规则编号、位置、理由、
  补偿控制措施、负责人与复核日期；未登记的例外视为违规。
- 修改本规范或新增工具规则时，同步更新 `.clang-format`、`.clang-tidy`、CI 配置和
  受影响的模块 README，并在提交说明中写明动机与影响范围。
- 首次引入 C++ 工具链时，同步更新 [平台架构与模块约定](architecture/overview.md)、
  [仓库说明](repository.md) 的工程约定与质量门禁章节。

## 9. 提交前与评审检查清单

- [ ] 无裸 `new`/`delete`/`malloc`，所有权由 RAII 与智能指针/容器表达
- [ ] 非拥有视图生命周期明确，未返回或保存悬垂的 `span`/`string_view`
- [ ] 所有外部输入已做长度与取值校验；下标访问有边界保证
- [ ] 所有 `[[nodiscard]]`/`std::expected` 返回值已处理错误分支
- [ ] 转换只用 `static_cast`；`reinterpret_cast`/`const_cast` 均在隔离边界并有理由
- [ ] 线程归属、锁与内存序已说明；无 detached 线程
- [ ] 热路径无堆分配、锁、异常、同步日志与格式化
- [ ] 公共 API 注释包含所有权、失败语义与线程安全说明
- [ ] 编译器告警、clang-tidy 0 问题；所有抑制均带理由与负责人
- [ ] sanitizer（ASan/UBSan/TSan）测试通过；解析类代码有 fuzz 用例
- [ ] 热路径改动附基准结果

## 附录 A：工具配置

仓库根目录已提供 [`.clang-format`](../.clang-format) 与 [`.clang-tidy`](../.clang-tidy)，
内容如下；修改任一处时同步更新本附录。具体规则集在首次引入 C++ 项目时按实际
编译器和标准库支持复核。

```yaml
# .clang-format
BasedOnStyle: Google
DerivePointerAlignment: false
PointerAlignment: Left
ColumnLimit: 100
```

```yaml
# .clang-tidy（-bugprone-easily-swappable-parameters 因误报率高被关闭）
Checks: >
  -*,
  bugprone-*,
  cert-*,
  cppcoreguidelines-*,
  hicpp-*,
  modernize-*,
  performance-*,
  -modernize-use-trailing-return-type,
  -cppcoreguidelines-avoid-magic-numbers,
  -readability-magic-numbers,
  -bugprone-easily-swappable-parameters
WarningsAsErrors: '*'
HeaderFilterRegex: '.*'
FormatStyle: file
```

## 附录 B：参考规范与工具

- [C++ Core Guidelines](https://isocpp.github.io/CppCoreGuidelines/)
- [Google C++ Style Guide](https://google.github.io/styleguide/cppguide.html)
- [Chromium C++ Style Guide](https://chromium.googlesource.com/chromium/src/+/main/styleguide/c++/c++.md)
- [LLVM Coding Standards](https://llvm.org/docs/CodingStandards.html)
- [SEI CERT C++ Coding Standard](https://wiki.sei.cmu.edu/confluence/display/cplusplus)
- [MISRA C++](https://www.misra.org.uk/)
- [GCC C++ Standards Support](https://gcc.sourceware.org/projects/cxx-status.html)
