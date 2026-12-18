Clear-Host
Write-Host '==============================================='
Write-Host '    Steam 创意工坊上传  -  长夜：元气拓展'
Write-Host '==============================================='
Write-Host ''
Write-Host ' 账号：xiaoxue2233   物品：新建（首次发布）'
Write-Host ' 若提示 password: 输密码；若提示 Steam Guard code: 输验证码。'
Write-Host ''
& 'C:\steamcmd\steamcmd.exe' +login xiaoxue2233 +workshop_build_item 'C:\Users\22659\Desktop\深空当铺_MOD开发\nightrun-character-skills\upload\publish.vdf' +quit
Write-Host ''
Write-Host '==============================================='
Write-Host ' 结束。出现 Success 即上传成功。'
Write-Host '==============================================='
Read-Host '按回车键关闭'
