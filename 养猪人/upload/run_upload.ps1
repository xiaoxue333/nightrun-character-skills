Clear-Host
Write-Host '==============================================='
Write-Host '    Steam 创意工坊上传  -  养猪人 mod'
Write-Host '==============================================='
Write-Host ''
Write-Host " 账号：$env:NRC_STEAM_ACCOUNT   物品：3854888118（更新）"
Write-Host ' 若提示 password: 输密码；若提示 Steam Guard code: 输邮箱验证码。'
Write-Host ''
$steamAccount = $env:NRC_STEAM_ACCOUNT
if ([string]::IsNullOrWhiteSpace($steamAccount)) {
    Write-Host '请先设置环境变量 NRC_STEAM_ACCOUNT 后再运行。'
    Read-Host '按回车键关闭'
    exit 1
}

& 'C:\steamcmd\steamcmd.exe' +login $steamAccount +workshop_build_item 'C:\Users\22659\Desktop\深空当铺_MOD开发\养猪人\upload\publish.vdf' +quit
Write-Host ''
Write-Host '==============================================='
Write-Host ' 结束。出现 Success 即上传成功。'
Write-Host '==============================================='
Read-Host '按回车键关闭'