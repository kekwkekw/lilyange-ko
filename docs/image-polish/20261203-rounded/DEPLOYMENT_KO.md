# CDN 배포 결과

메뉴 32개 이미지 정본과 catalog를 반영하고 기존 update_pipeline.py로 CDN 파일을 생성·적용했다.

- 생성 변경: PNG 32개 + images.json + manifest.json = 34개.
- 이미지 연결 32개는 ID·이름·크기·매칭 키를 유지했다.
- 대상 외 이미지 연결과 텍스트 사전 참조는 변경하지 않았다.
- 이미지 변경 커밋: 85d79a5 (Restore rounded menu artwork and refine navigation label outlines).
- origin/main 게시 완료. 공개 raw CDN에서 32개 PNG와 images.json·manifest.json을 다시 읽어 34/34개 바이트 일치를 확인했다.
- 원격 확인 근거: remote_check.json. 작업 전 배포 파일은 publish/backup에 보존했다.
- A90 실기: NOT_CHECKED. 이번 작업에서 기기를 조작하지 않았다.
