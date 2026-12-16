# Kiln

소스를 넣으면 **Windows 네이티브 `.exe`가 바로 나오는** 새 프로그래밍 언어입니다.
gcc·LLVM·링커 없이 컴파일러가 x64 기계어와 PE 파일을 직접 씁니다.

- 결과물: 의존성 없는 단일 `.exe` (hello world 2.5KB)
- 실행 속도: `fib(35)` 222ms (Python 2601ms, 약 12배)
- 컴파일: 수십 ms

## 설치 (PowerShell)

```powershell
irm https://raw.githubusercontent.com/ssayuz/kiln/main/install.ps1 | iex
```

`%LOCALAPPDATA%\kiln\bin`에 설치되고 PATH에 등록됩니다. 다시 실행하면 업데이트됩니다.

**설치 후에는 Kiln 코드를 PowerShell 창에 그대로 붙여넣고 Enter만 치면 바로 실행됩니다.** (새 PowerShell 창부터 적용)
코드가 `@`나 `//`로 시작하면 Kiln으로 인식하고, `@ main`의 중괄호가 다 닫히면 실행합니다.
cmd에서는 `kiln`만 입력하면 붙여넣기 모드가 열립니다.

```powershell
kiln run hello.kn            # 컴파일 후 바로 실행
kiln build hello.kn          # hello.exe 생성
kiln build hello.kn -o app.exe
```

## 문법

```
@ fib(n int) int {
    n < 2 ? <- n
    <- fib(n - 1) + fib(n - 2)
}

@ main {
    name = "kiln"            // 상수
    count ~ 0                // 변수
    loop i 0..100 {
        i % 3 == 0 ? count += 1
    }
    >> "hello from", name    // 출력: hello from kiln
    >> count, fib(20)
}
```

| 문법 | 뜻 |
|---|---|
| `@ name(a int, b str) int { }` | 함수 (인자 없으면 괄호 생략 가능, 반환 타입 생략 시 없음) |
| `x = 1` | 상수 선언 (다시 바꿀 수 없음) |
| `x ~ 1` | 변수 선언 (이후 `x = 2`, `x += 1` 가능) |
| `<- value` | 반환 |
| `>> a, b, c` | 공백으로 이어서 한 줄 출력 |
| `cond ? stmt` / `cond ? { } : { }` | 조건문 (`: cond2 ? ...`로 else-if) |
| `a > b ? a : b` | 조건식 |
| `loop { }` / `loop cond { }` / `loop i 0..n { }` | 반복 (범위는 끝 미포함) |
| `stop` / `next` | 반복 종료 / 다음 반복 |
| `and or not` (또는 `&& \|\| !`) | 논리 연산 |
| 타입 | `int` (64비트), `bool`, `str` |

## Kiln만의 기능

**자동 컴파일타임 계산.** 인자가 상수이고 부작용 없는 호출은 컴파일러가 미리 계산해 결과만 넣습니다.
`gcd(1071, 462)`는 실행 파일 안에서 그냥 `21`입니다. 표시할 필요 없습니다.

**`time` 블록.** 벤치마크가 언어 기능입니다.

```
time "sort" {
    ...
}
// sort: 12.345 ms
```

**`!!` 검사.** 조건이 거짓이면 줄 번호와 메시지를 찍고 종료 코드 1로 끝납니다.

```
!! balance >= 0, "balance went negative"
// check failed at line 12: balance went negative
```

**섀도잉 금지.** 이미 있는 이름을 다시 선언하면 컴파일 에러라서 이름 실수가 조용히 넘어가지 않습니다.

## 소스에서 빌드

```powershell
dotnet build -c Release
.\bin\Release\net8.0\kiln.exe run examples\hello.kn
```

## 로드맵

- [x] v0.1: int/bool/str, 함수, 조건, 반복, 출력, time, !!, 컴파일타임 계산
- [ ] 배열 · 구조체
- [ ] 문자열 연산 · 포맷
- [ ] 파일 입출력 · 명령줄 인자
- [ ] C 라이브러리(DLL) 직접 호출
- [ ] 레지스터 할당 최적화
- [ ] VS Code 문법 강조 · LSP
