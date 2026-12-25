# ClearVision 实验室虚拟 PLC + TCP 模拟套件

在无真机环境下，一键在本地回环（`127.0.0.1`）拉起 4 套通讯虚拟服务，与 ClearVision 全局通讯设置中的实验室一键预设 Profile 100% 对齐。

## 1. 一键启动

仓库根目录执行（按 `Ctrl+C` 自动停止全部子进程）：

- **Windows PowerShell**：
  ```powershell
  & ".\scripts\start-virtual-lab.ps1"
  ```
- **Linux / macOS**：
  ```bash
  ./scripts/start-virtual-lab.sh
  ```

> **依赖说明**：MC、FINS 与 TCP Peer 均为 **纯 Python 3 标准库**（零第三方依赖）。仅 Modbus TCP 依赖 `pymodbus>=3.6,<4`；若未安装 `pymodbus`，启动脚本会打印提示并优雅跳过 Modbus，继续正常启动其余三项服务。如需启用 Modbus：
> ```bash
> pip install -r tools/virtual-plc/modbus/requirements.txt
> ```

---

## 2. 默认端口与全局设置 Profile 对齐表

| ClearVision 预设 Profile | 协议 | 默认地址与端口 | 关键参数 | 依赖 |
| :--- | :--- | :--- | :--- | :--- |
| `lab-modbus` | Modbus TCP | `127.0.0.1:1502` | `UnitId = 1` | `pymodbus`（可选） |
| `lab-mc` | Mitsubishi MC 3E (Binary) | `127.0.0.1:5002` | Word/Bit 批量读写 | Python 标准库 |
| `lab-fins` | Omron FINS/TCP | `127.0.0.1:9600` | `ServerNode = 1`, `ClientNode = 2` | Python 标准库 |
| `lab-tcp` | Virtual TCP Peer | `127.0.0.1:19000` | Text 模式，分隔符 `\r\n` | Python 标准库 |

---

## 3. 点位、寄存器与报文速查

### Modbus TCP (`lab-modbus`, `127.0.0.1:1502`, Unit 1)
- **预设绑定点位**（与前端 `lab-modbus` 一键预设对齐）：
  - `HR0`（命令：`0=空闲`, `1=启动`, `9=复位`，支持 `ReadHolding` / `WriteSingle`）
  - `HR1`（状态：`0=空闲`, `100=运行中`, `200=完成`, `500=错误`，支持 `ReadHolding`）
  - `HR10`（检测结果：`1=OK`, `2=NG`，启动初始值 `1234`，支持 `ReadHolding` / `WriteSingle`）
- **扩展握手与状态位**：`HR2`（Sequence 写入）、`HR3`（Sequence Echo 回显）、`HR4`（ErrorCode）、`Coil 1`（心跳翻转）、`Coil 2`（就绪常为 `True`）、`Coil 10..13`（握手状态视图）

### Mitsubishi MC 3E (`lab-mc`, `127.0.0.1:5002`)
- **连通性探针**：`D0` 初始值 `0x1234`（十进制 `4660`）
- **预设绑定点位**：`D100`（检测总结果 `1=OK, 2=NG`）、`D101`（缺陷数量）；其他任意 `D` 字寄存器与位元件均支持读写持久化

### Omron FINS/TCP (`lab-fins`, `127.0.0.1:9600`)
- **连通性探针**：`DM0`（Area `0x82`）初始值 `0x1234`（十进制 `4660`）
- **预设绑定点位**：`DM100`（检测总结果 `1=OK, 2=NG`）、`DM101`（缺陷数量）；其他任意 `DM` 字区与标准位区均支持读写持久化

### Virtual TCP Peer (`lab-tcp`, `127.0.0.1:19000`)
默认 `--mode text`、`--delimiter "\r\n"`、`--ack-prefix "ACK:"`（与 `lab-tcp` 的 `Client / UTF8 / Line(CRLF) / StripDelimiter=true` 预设匹配）：
- 发送 `PING\r\n` → 回复 `PONG\r\n`
- 发送 `TRIG\r\n` 或 `TRIGGER\r\n` → 回复 `START\r\n`
- 发送 `RESULT,OK,4\r\n`、`OK\r\n`、`NG\r\n` 或其他任意报文 → 回复 `ACK:<原报文>\r\n`
- 常用调试参数（单独运行 `python3 tools/virtual-plc/tcp/virtual_tcp_peer.py` 时可用）：
  - `--static-reply ACK`：将默认回包覆盖为固定内容 `ACK`
  - `--no-reply`：只打印日志不回包，用于测试 `TcpCommunicationOperator` 的 `SendOnly` 模式
  - `--mode hex`：十六进制原始字节模式（默认原样回显，可配合 `--static-reply "06"` 固定回包）

---

## 4. 快速自测

```bash
# TCP Peer 自包含自测（无需预先启动服务）
python3 tools/virtual-plc/tcp/test_client.py

# 对已运行的 lab 套件做线上冒烟检测
python3 tools/virtual-plc/tcp/test_client.py --connect --host 127.0.0.1 --port 19000
python3 tools/virtual-plc/mc-fins/test_client.py --host 127.0.0.1 --mc-port 5002 --fins-port 9600
python3 tools/virtual-plc/modbus/test_client.py --host 127.0.0.1 --port 1502 --unit-id 1
```

---

## 5. 安全回环说明

- 一键实验室脚本默认**仅绑定 `127.0.0.1` 回环地址**，不会向局域网或公网暴露端口。
- 本套件仅作开发、联调与自动化回归测试替身，不含真实 PLC 扫描逻辑与工业安全联锁；**严禁**将产线现场真实 PLC IP 误配到实验室自动化脚本中。
