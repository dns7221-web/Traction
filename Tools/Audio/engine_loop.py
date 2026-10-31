"""
엔진 루프 클립 재가공 도구 (11일차).

왜 다시 만드나: 8일차의 bike_engine_loop.wav는 원본의 1.30~4.90초를 잘라 만들었는데, 원본은 rpm이 서서히
오르는 녹음이라 그 구간 안에서도 기본 주파수가 86 → 107 Hz로 오른다. 그래서 루프 한 번 안에서 피치가 20%
오르다가 이음매에서 뚝 떨어졌고, 파일 시작이 원본의 페이드인 구간이라 처음 30 ms가 거의 무음이었다.
게임에서는 3.6초마다 "오르다 끊기는" 박동으로 들렸다.

방법
1. ffmpeg로 원본 mp3를 모노 44.1 kHz로 푼다(3D 사운드는 모노여야 정위가 잡힌다).
2. 40 ms마다 정규화 자기상관으로 기본 주파수를 잰다.
3. 읽는 속도를 시간에 따라 바꿔(가변 리샘플링) 기본 주파수를 하나로 편다 — 녹음에 든 rpm 변화를 지운다.
   rpm에 따른 피치는 게임에서 AudioSource.pitch가 만들므로, 클립 자체는 rpm이 일정해야 한다.
4. 0.3초 창 음량을 절반만큼 고르게 한다. 원본의 음량 출렁임이 루프 주기로 반복되면 "와와" 하고 들린다.
5. 끝부분 중 시작과 파형이 가장 닮은 지점을 찾아 거기서 시작으로 크로스페이드한다. 위상이 맞으니 선형
   크로스페이드로도 음량이 꺼지지 않는다.

실행: python Tools/Audio/engine_loop.py <원본.mp3> <출력.wav>
필요: PATH의 ffmpeg, numpy
"""
import subprocess
import sys
import wave

import numpy as np

SR = 44100
# 원본에서 쓸 구간(초). 앞쪽 1.5초는 페이드인 겸 저rpm(78~86 Hz), 7.6초 뒤는 페이드아웃이다.
REGION = (1.6, 7.5)
# 기본 주파수 탐색 범위(Hz). 원본은 78~116 Hz — 범위를 좁혀 두 배/절반 주기를 잘못 잡지 않게 한다.
F_MIN, F_MAX = 70.0, 130.0
HOP, WIN = 0.04, 0.08          # 피치 측정 간격과 창 길이(초)
LEVEL_WIN = 0.3                # 음량 고르기 창(초)
XFADE = 0.15                   # 이음매 크로스페이드 길이(초)
SPLICE_SEARCH = 1.0            # 이음매 후보를 찾을 끝부분 길이(초)
# 8일차 클립의 RMS(-15.2 dBFS)에 맞춘다. 인스펙터의 idle/maxVolume이 그 음량 기준으로 맞춰져 있다.
TARGET_RMS_DBFS = -15.2


def decode(path):
    cmd = ["ffmpeg", "-v", "error", "-i", path, "-ac", "1", "-ar", str(SR), "-f", "s16le", "-"]
    raw = subprocess.run(cmd, capture_output=True, check=True).stdout
    return np.frombuffer(raw, dtype="<i2").astype(np.float64)


def pitch_track(x):
    """(시각[초], 기본 주파수[Hz]) 배열. 자기상관 최댓값을 포물선 보간으로 샘플 아래까지 다듬는다."""
    hop, win = int(HOP * SR), int(WIN * SR)
    lags = np.arange(int(SR / F_MAX), int(SR / F_MIN) + 1)
    times, freqs = [], []
    for start in range(0, len(x) - win - lags[-1], hop):
        base = x[start:start + win]
        corr = np.empty(len(lags))
        for k, lag in enumerate(lags):
            shifted = x[start + lag:start + lag + win]
            corr[k] = np.dot(base, shifted) / (np.sqrt(np.dot(base, base) * np.dot(shifted, shifted)) + 1e-9)
        k = int(np.argmax(corr))
        offset = 0.0
        if 0 < k < len(lags) - 1:
            a, b, c = corr[k - 1], corr[k], corr[k + 1]
            offset = 0.5 * (a - c) / (a - 2 * b + c + 1e-12)
        times.append((start + win / 2) / SR)
        freqs.append(SR / (lags[k] + offset))
    freqs = np.array(freqs)
    # 튀는 값 하나가 재생 속도를 흔들지 않게 중앙값 5개 → 이동평균 5개로 다듬는다.
    med = np.array([np.median(freqs[max(0, i - 2):i + 3]) for i in range(len(freqs))])
    smooth = np.convolve(np.pad(med, 2, mode="edge"), np.ones(5) / 5, mode="valid")
    return np.array(times), smooth


def flatten_pitch(x, times, freqs, f0):
    """입력 위치를 f0 / f(t)씩 전진시키며 선형 보간으로 읽는다 — 출력의 기본 주파수가 f0로 고정된다."""
    out = []
    p = REGION[0] * SR
    end = REGION[1] * SR
    while p < end:
        f = np.interp(p / SR, times, freqs)
        i = int(p)
        t = p - i
        out.append(x[i] * (1 - t) + x[i + 1] * t)
        p += f0 / f
    return np.array(out)


def level(y):
    """0.3초 창 RMS의 출렁임을 절반만큼 줄인다(제곱근 게인). 완전히 펴면 엔진 특유의 맥동까지 사라진다."""
    n = int(LEVEL_WIN * SR)
    power = np.convolve(y * y, np.ones(n) / n, mode="same")
    env = np.sqrt(power + 1e-9)
    return y * np.sqrt(np.mean(env) / env)


def make_loop(y):
    """y[e:e+X]가 y[0:X]와 가장 닮은 e를 찾아, 시작 X를 그쪽에서 이어지게 섞는다. 결과 길이는 e."""
    x_len = int(XFADE * SR)
    head = y[:x_len]
    first = len(y) - x_len - int(SPLICE_SEARCH * SR)
    best_e, best_c = first, -2.0
    for e in range(first, len(y) - x_len):
        tail = y[e:e + x_len]
        c = np.dot(head, tail) / (np.sqrt(np.dot(head, head) * np.dot(tail, tail)) + 1e-9)
        if c > best_c:
            best_e, best_c = e, c
    loop = y[:best_e].copy()
    fade_in = np.linspace(0.0, 1.0, x_len)
    # 시작은 "끝 다음에 올 소리"(y[e:])로 열려서 점점 원래 시작(y[0:])으로 넘어간다. 끝 → 시작이 y[e-1] → y[e]로 이어진다.
    loop[:x_len] = head * fade_in + y[best_e:best_e + x_len] * (1.0 - fade_in)
    return loop, best_c


def main(src, dst):
    x = decode(src)
    times, freqs = pitch_track(x)
    inside = (times >= REGION[0]) & (times <= REGION[1])
    f0 = float(np.median(freqs[inside]))
    print(f"구간 기본 주파수 {freqs[inside].min():.1f}~{freqs[inside].max():.1f} Hz → {f0:.1f} Hz로 고정")

    y = level(flatten_pitch(x, times, freqs, f0))
    loop, match = make_loop(y)
    loop *= 10 ** (TARGET_RMS_DBFS / 20) * 32767 / np.sqrt(np.mean(loop * loop))
    peak = np.max(np.abs(loop))
    if peak > 32000:
        loop *= 32000 / peak
    print(f"루프 {len(loop) / SR:.2f}초, 이음매 파형 유사도 {match:.3f}, 피크 {20 * np.log10(np.max(np.abs(loop)) / 32767):.1f} dBFS")

    with wave.open(dst, "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(SR)
        w.writeframes(np.round(loop).astype("<i2").tobytes())


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
