# 배포 준비 상태

메뉴 32개 이미지 정본과 catalog를 반영하고 기존 update_pipeline.py로 CDN 파일을 생성·적용했다.

- 생성 변경: PNG 32개 + images.json + manifest.json = 34개.
- 이미지 연결 32개는 ID·이름·크기·매칭 키를 유지했다.
- 대상 외 이미지 연결과 텍스트 사전 참조는 변경하지 않았다.
- Git 게시와 원격 CDN 일치는 게시 후 이 파일에 추가 기록한다.
- A90 실기: NOT_CHECKED. 이번 작업에서 기기를 조작하지 않았다.
