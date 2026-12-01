# Thuật ngữ

## Symlink

Symbolic link (liên kết tượng trưng): một "lối tắt" ở cấp hệ thống file. File `A` là symlink trỏ tới file `B` thì mọi
chương trình mở `A` thực chất đọc/ghi vào `B`. Khác shortcut `.lnk` của Windows ở chỗ chương trình không cần biết nó là
link. Tạo trên Windows: `mklink A B` (cần quyền admin hoặc bật Developer Mode).

Ghi file kiểu "ghi ra file tạm rồi đổi tên đè lên" sẽ thay chính cái symlink bằng file thường, làm đứt liên kết; muốn giữ
liên kết thì phải ghi vào file đích mà symlink trỏ tới.
